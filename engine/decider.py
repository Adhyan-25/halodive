"""Desktop fast path. The small local model can return text, never instructions."""

import http.client
import json
import re
import threading
import time
from datetime import datetime
from decimal import Decimal, localcontext

MODEL = "qwen3:0.6b"
MODEL_TIMEOUT = 1.5
MATH = re.compile(
    r"(?:(?:what is|what's|calculate)\s+)?(-?\d{1,10}(?:\.\d{1,6})?)\s*"
    r"(\+|plus|-|minus|times|x|\*|multiplied by|/|divided by)\s*(-?\d{1,10}(?:\.\d{1,6})?)"
)
QUESTION = re.compile(r"(?:what (?:is|are)|what's|who (?:is|was)|define) [\w '-]{2,78}")
CONTEXT = re.compile(
    r"\b(?:this|that|here|these|those|it|its|they|them|above|below|my|our|your|me|you|current|today|now|"
    r"latest|recent|price|weather|screen|page|app|window|website|site|tab|field|button|file|document|"
    r"selected|active|visible|open|go|launch|close|click|press|write|send|copy|paste|type|search|find|"
    r"delete|run|show|then|also|and|or|next|previous|password|key|token|email|account|code|"
    r"clipboard|cursor|highlighted|image|photo|picture|video|screenshot|attachment|address|"
    r"message|row|column|menu|link|browser|folder|desktop|display|right|left|top|bottom|"
    r"previously|earlier|personal|private|secret|passcode|login|payment|balance)\b"
)
INCOMPLETE = re.compile(r"\b(?:a|an|the|for|from|to|of|on|in|with|by|about|at|is|are|was|called|named)$")


def normalize(text):
    return " ".join(text.casefold().strip().rstrip("?.!").split())


def instant(text):
    words = normalize(text)
    if words in {"what time is it", "what is the time", "what's the time", "current time"}:
        return datetime.now().strftime("%H:%M")
    if words in {"what day is it", "what day is it today", "what is today's date", "what's today's date", "today's date"}:
        return datetime.now().strftime("%A, %d %B %Y")
    match = MATH.fullmatch(words)
    if not match:
        return None
    left, op, right = match.groups()
    a, b = Decimal(left), Decimal(right)
    with localcontext() as ctx:
        ctx.prec = 32
        if op in {"+", "plus"}:
            result = a + b
        elif op in {"-", "minus"}:
            result = a - b
        elif op in {"/", "divided by"}:
            if not b:
                return "Division by zero is undefined."
            result = a / b
        else:
            result = a * b
        return format(result.normalize(), "f")


def simple_question(text):
    words = normalize(text)
    return bool(QUESTION.fullmatch(words) and not CONTEXT.search(words)
                and not INCOMPLETE.search(words) and len(words.split()) <= 10)


def quick_answer(text):
    """Ask the optional text decider once. Fall through on cold starts or uncertain output."""
    # Speech recognition may omit punctuation. Give partial and typed
    # questions the same shape and reject the model echoing the subject.
    question = text.strip().rstrip("?.!")
    question = re.sub(r"^define\s+", "What is ", question, flags=re.I) + "?"
    subject = re.sub(r"^(?:what (?:is|are)|what's|who (?:is|was)) ", "", normalize(question))
    conn = http.client.HTTPConnection("127.0.0.1", 11434, timeout=MODEL_TIMEOUT)
    try:
        payload = {
            "model": MODEL, "think": False, "stream": False, "keep_alive": "5m",
            "system": "Answer briefly. Give only the essential fact, in one very short sentence. Omit dates, nationalities and extra details. If uncertain, reply PASS.",
            "prompt": question, "options": {"num_predict": 32, "temperature": 0, "num_ctx": 1024},
        }
        conn.request("POST", "/api/generate", json.dumps(payload), {"Content-Type": "application/json"})
        response = conn.getresponse()
        if response.status != 200:
            return None
        data = json.loads(response.read(16384))
        if (not isinstance(data, dict) or data.get("done") is not True or data.get("error")
                or data.get("done_reason") not in (None, "stop")):
            return None
        answer = data.get("response")
        if (isinstance(answer, str) and 0 < len(answer.strip()) <= 512
                and not re.search(r"\bPASS\b", answer, re.I)
                and normalize(answer) not in (normalize(question), subject, re.sub(r"^(?:a|an|the) ", "", subject))):
            return answer.strip()
    except (OSError, ValueError, http.client.HTTPException):
        pass
    finally:
        conn.close()
    return None


def decide(text, enabled):
    answer = instant(text)
    if answer is None and enabled and simple_question(text):
        return quick_answer(text)
    return answer


class QuickSession:
    """One in-flight text reply per desktop worker, never a queue of guesses.

    Only the request loop consumes replies. The inference thread has no access
    to the desktop pipe, planner, screen, settings or conversation history.
    """

    def __init__(self, budget=0.65):
        self.budget = budget
        self.pending = None
        self.consumed = None

    def prepare(self, text, turn):
        if turn is None or not simple_question(text) or instant(text) is not None:
            return
        key = (turn, normalize(text))
        if self.consumed == key:
            return
        if self.pending is not None:
            prior, _, ready, _ = self.pending
            if prior == key or not ready.is_set():
                return
        ready = threading.Event()
        result = []

        def infer():
            try:
                result.append(quick_answer(text))
            except Exception:
                # An optional helper cannot interrupt the normal planner.
                pass
            finally:
                ready.set()

        self.pending = key, time.monotonic() + MODEL_TIMEOUT, ready, result
        try:
            threading.Thread(target=infer, name="quick-answer", daemon=True).start()
        except RuntimeError:
            ready.set()

    def answer(self, text, turn):
        # Non-speech and older callers have no preview to join.
        if turn is None:
            turn = object()
        key = (turn, normalize(text))
        if self.consumed == key or not simple_question(text):
            return None
        self.prepare(text, turn)
        self.consumed = key
        job = self.pending
        if job is None or job[0] != key:
            return None
        _, deadline, ready, result = job
        # The time spent speaking is free. Only the final turn may wait,
        # bounded by both the desktop budget and the original model timeout.
        remaining = max(0.0, deadline - time.monotonic())
        if not ready.wait(min(self.budget, remaining)):
            return None
        self.pending = None
        return result[0] if result else None

    def close(self):
        self.pending = self.consumed = None
