"""Local partial-transcript decisions for the streaming Windows microphone."""

import asyncio
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from halodive.audio.voice import VoicePipeline
from halodive.decide.local import MILD, LocalDecider, risky


# With no pause or "then", only a self-contained screen lookup can start.
# A repeated fragment like "find the first" still needs its object.
_LOOKUP = re.compile(
    r"^(?:(?:please|can you|could you|hey halodive|halodive)[, ]+)*"
    r"(?:find|locate|identify|highlight|describe|read|summari[sz]e|explain|"
    r"compare|list|show me|tell me|what|where|which|who|how)\b"
)
_OBJECT = re.compile(
    r"\b(?:screen|page|website|window|tab|article|document|table|chart|graph|"
    r"headings?|contents?|results?|text|links?|buttons?|fields?|box|menu|"
    r"options?|items?|images?|errors?|messages?|rows?|columns?|here|visible)\Z"
)


class WindowsDecider(LocalDecider):
    """The default offline decider returns unknown for intent_complete.
    Supply the boundary and stability evidence measured by the Windows client.
    No model text, screen data, audio, or credentials enter this process.
    """

    boundary = False
    stable = False
    consistent = False

    async def decide(self, questions, *, text="", **kwargs):
        answers = await super().decide(questions, text=text, **kwargs)
        clean = text.lower().strip(" .?!,")
        tail = clean.split()[-1] if clean else ""
        incomplete = tail in {
            "the", "an", "a", "for", "with", "in", "from", "on", "to", "into", "of",
            "and", "or", "then", "but", "that", "named", "called", "about", "by", "my",
            "first", "second", "last", "next", "using", "between", "as", "if", "after",
            "before", "whose", "where", "which", "when", "while", "without", "under",
        }
        # Free-form data, consequential requests and revisions must settle.
        ambiguous = risky(clean) or MILD.search(clean) or re.search(
            r"\b(type|paste|write|dictate|press|submit|enter|actually|instead|except|unless|"
            r"not|don['’]?t|cancel|stop|close|change|replace|save|install|download|disable|"
            r"never|wait|ignore|scratch that|never mind|undo|edit|move|cut|copy)\b", clean
        )
        lookup = (self.consistent and _LOOKUP.match(clean) and _OBJECT.search(clean)
                  and not re.search(r"\b(?:and|then|click|select|open|launch|run|toggle|apply)\b", clean))
        for answer in answers:
            if answer.name == "addressed_to_agent" and re.match(
                r"^(?:describe|read|summari[sz]e|explain|compare|translate|identify|locate|select|"
                r"navigate|filter|sort|highlight|check|list|tell me|what|where|which|who|how)\b", clean
            ):
                answer.probability = 0.9
            if answer.name == "intent_complete":
                answer.probability = (
                    0.9 if not incomplete and not ambiguous and (self.boundary or self.stable or lookup)
                    else 0.0
                )
        return answers


async def evaluate(pipeline, sample):
    text = sample["text"]
    if len(text.split()) < pipeline.min_words_for_intent:
        return False
    pipeline.decider.boundary = sample.get("boundary", False)
    pipeline.decider.stable = sample.get("stable", False)
    pipeline.decider.consistent = sample.get("consistent", False)
    if len(text.split()) < 4 and not pipeline.decider.boundary:
        return False
    score, _ = await pipeline._addressed(text, partial=True)
    return score is not None and score >= pipeline.act_threshold


if __name__ == "__main__":
    pipeline = VoicePipeline(None, WindowsDecider(), min_words_for_intent=3)
    with asyncio.Runner() as loop:
        for line in sys.stdin.buffer:
            try:
                ready = loop.run(evaluate(pipeline, json.loads(line)))
            except Exception:
                ready = False
            print("ready" if ready else "listen", flush=True)
