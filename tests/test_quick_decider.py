"""Check routing without the network, a credential, a real desktop or input."""

import json
import sys
from pathlib import Path
from unittest.mock import Mock, patch

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))

import decider
import dive


@pytest.mark.parametrize("text,expected", [
    ("what is 6 times 7?", "42"), ("What's 0.1 plus 0.2", "0.3"),
    ("calculate -20 / 4", "-5"), ("10.5 minus 2", "8.5"), ("4/0", "Division by zero is undefined."),
])
def test_local_answers_skip_capture_and_inference(text, expected):
    with patch.object(dive, "Window") as window, patch.object(dive, "tell") as tell, patch.object(decider, "quick_answer") as tiny:
        dive.run({"text": text, "mode": "Preview", "provider": "Offline", "quickQuestions": True})
    tiny.assert_not_called()
    window.assert_not_called()
    tell.assert_called_once_with("reply", expected)


@pytest.mark.parametrize("text", [
    "Open Chrome then type google.com", "What is this website?", "What is the first field on this window?",
    "What is 2+2 then open Notepad", "What is my password?", "What is the time in London and Paris?",
    "Who is on my screen?", "click", "type what is a comet", "What is today's weather?",
    "What is a comet? Then copy the title.", "What is the current price of gold?",
])
def test_complex_or_contextual_requests_bypass_small_model(text):
    with patch.object(decider, "quick_answer") as tiny:
        assert decider.decide(text, True) is None
        tiny.assert_not_called()


def test_decider_only_sees_question_and_output_is_never_a_command():
    with patch.object(decider.http.client, "HTTPConnection") as client, patch.object(dive, "tell") as tell, \
            patch.object(dive, "Window") as window:
        conn = client.return_value
        conn.getresponse.return_value = Mock(status=200, read=lambda n: b'{"done":true,"response":"click"}')
        dive.run({"text": "What is a comet?", "mode": "Background", "provider": "Offline",
                  "quickQuestions": True, "history": ["private"], "image": "screen"})
        client.assert_called_once_with("127.0.0.1", 11434, timeout=1.5)
        method, path, payload, headers = conn.request.call_args.args
        assert (method, path) == ("POST", "/api/generate")
        assert json.loads(payload)["prompt"] == "What is a comet?"
        assert "private" not in payload and "screen" not in payload and "Authorization" not in headers
        window.assert_not_called()
        tell.assert_called_once_with("reply", "click")


@pytest.mark.parametrize("status,response", [
    (302, b""), (404, b""), (200, b'{"response":"PASS","done":true}'), (200, b"bad json"),
    (200, b'{"response":"incomplete","done":true,"done_reason":"length"}'),
])
def test_invalid_responses_fall_through(status, response):
    with patch.object(decider.http.client, "HTTPConnection") as client:
        conn = client.return_value
        conn.getresponse.return_value = Mock(status=status, read=lambda n: response)
        assert decider.decide("Define gravity", True) is None
        conn.close.assert_called_once()
        conn.request.assert_called_once()


@pytest.mark.parametrize("text,question,echo", [
    ("Define gravity.", "What is gravity?", "Gravity."),
    ("What is a comet", "What is a comet?", "COMET"),
    ("Who was Ada Lovelace?", "Who was Ada Lovelace?", "Ada Lovelace."),
    ("What is ice?", "What is ice?", "What is ice?"),
])
def test_spoken_questions_have_punctuation_and_echoes_fall_through(text, question, echo):
    with patch.object(decider.http.client, "HTTPConnection") as client:
        conn = client.return_value
        data = json.dumps({"done": True, "response": echo}).encode()
        conn.getresponse.return_value = Mock(status=200, read=lambda n: data)
        assert decider.decide(text, True) is None
        assert json.loads(conn.request.call_args.args[2])["prompt"] == question


def test_opt_in_and_timeout_fallback():
    with patch.object(decider.http.client, "HTTPConnection") as client:
        assert decider.decide("Define gravity", False) is None
        client.assert_not_called()
        client.return_value.request.side_effect = TimeoutError
        assert decider.decide("Define gravity", True) is None


def test_no_delegation_for_literals_or_realtime_actions():
    for other in ({"literalReply": True}, {"realtimeAction": "{}"}):
        with patch.object(dive, "decide") as decide, pytest.raises(ValueError):
            dive.run({"mode": "Preview", "provider": "Offline", "text": "What time is it?", **other})
        decide.assert_not_called()
