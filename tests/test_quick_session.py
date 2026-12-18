"""QuickSession prefetch decisions without model or network calls."""

import sys
import threading
import time
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))

import decider
import dive


def test_matching_normalized_question_consumes_one_prepared_answer():
    with patch.object(decider, "quick_answer", return_value="A comet is icy debris.") as quick:
        session = decider.QuickSession(budget=0.2)
        try:
            session.prepare("What is a comet", "turn-1")
            assert session.answer("what is a comet?!", "turn-1") == "A comet is icy debris."
            assert session.answer("what is a comet?", "turn-1") is None
            quick.assert_called_once_with("What is a comet")
        finally:
            session.close()


def test_correction_drops_stale_prep_and_screen_requests_are_skipped():
    started = threading.Event()
    with patch.object(decider, "quick_answer", side_effect=lambda _: started.set() or "Old answer") as quick:
        session = decider.QuickSession(budget=0.2)
        try:
            session.prepare("What is a comet?", "turn-1")
            assert started.wait(0.5)
            # A corrected question must not receive the answer prepared for the old text.
            assert session.answer("What is this screen?", "turn-1") is None
            session.prepare("What is this screen?", "turn-2")
            assert session.answer("What is this screen?", "turn-2") is None
            quick.assert_called_once_with("What is a comet?")
        finally:
            session.close()


def test_hung_attempt_is_bounded_and_never_overlapped():
    started = threading.Event()
    release = threading.Event()

    def hung(_text):
        started.set()
        release.wait(2)
        return "late answer"

    with patch.object(decider, "quick_answer", side_effect=hung) as quick:
        session = decider.QuickSession(budget=0.05)
        try:
            session.prepare("Define gravity", "turn-1")
            assert started.wait(0.5)
            before = time.monotonic()
            assert session.answer("Define gravity?", "turn-1") is None
            assert time.monotonic() - before < 0.5
            # A new turn cannot start another inference while the first worker hangs.
            assert session.answer("Define gravity", "turn-2") is None
            quick.assert_called_once_with("Define gravity")
        finally:
            release.set()
            session.close()


def test_failed_attempt_is_not_retried_for_turn_but_fresh_turn_can_try():
    with patch.object(decider, "quick_answer", side_effect=[None, "A force."]) as quick:
        session = decider.QuickSession(budget=0.2)
        try:
            session.prepare("Define gravity", "turn-1")
            assert session.answer("Define gravity?", "turn-1") is None
            assert session.answer("Define gravity?", "turn-1") is None
            quick.assert_called_once_with("Define gravity")

            assert session.answer("Define gravity?", "turn-2") == "A force."
            assert quick.call_count == 2
        finally:
            session.close()


def test_fresh_turn_does_not_reuse_previous_answer():
    with patch.object(decider, "quick_answer", side_effect=["First answer", "Second answer"]) as quick:
        session = decider.QuickSession(budget=0.2)
        try:
            session.prepare("Who is Ada Lovelace?", "turn-1")
            assert session.answer("Who is Ada Lovelace?", "turn-1") == "First answer"
            assert session.answer("Who is Ada Lovelace?", "turn-2") == "Second answer"
            assert quick.call_count == 2
        finally:
            session.close()


def test_worker_only_emits_the_final_answer_without_screen_or_actions():
    worker = dive.VoiceWorker()
    try:
        with patch.object(decider, "quick_answer", return_value="click") as tiny, \
                patch.object(dive, "Window") as window, patch.object(dive, "tell") as tell:
            worker.prepare_answer({"prepareAnswer": "What is a comet", "answerTurn": 7})
            tell.assert_not_called()
            dive.run({"text": "what is a comet?", "mode": "Background", "provider": "Ollama",
                      "quickQuestions": True, "answerTurn": 7, "history": ["private"]}, worker=worker)
            tiny.assert_called_once_with("What is a comet")
            window.assert_not_called()
            assert [call.args[0] for call in tell.call_args_list] == ["status", "reply"]
            tell.assert_called_with("reply", "click")
    finally:
        worker.close()


def test_live_planner_answers_once_if_preview_is_still_running():
    worker = dive.VoiceWorker()
    worker.quick = decider.QuickSession(budget=0.03)
    release = threading.Event()
    finished = threading.Event()

    def stalled(_):
        release.wait(2)
        finished.set()
        return "Too late"

    request = dict(text="What is a comet?", spoken=True, mode="Background", live=True,
                   provider="Ollama", quickQuestions=True, answerTurn=9, started=123)
    try:
        with patch.object(decider, "quick_answer", side_effect=stalled) as tiny, \
                patch.object(dive, "Window") as window, patch.object(dive, "tell") as tell, \
                patch.object(dive, "ask", return_value={"image": "fixture"}), \
                patch.object(dive, "next_step", return_value={"op": "done", "text": "Planner answer"}) as plan:
            window.return_value.size = (640, 480)
            worker.prepare_answer({"prepareAnswer": "What is a comet", "answerTurn": 9})
            dive.run(request, worker=worker)
            plan.assert_called_once_with(request, "fixture", [])
            release.set()
            assert finished.wait(0.5)
            tiny.assert_called_once_with("What is a comet")
            assert [call.args[1] for call in tell.call_args_list if call.args[0] == "reply"] == ["Planner answer"]
    finally:
        release.set()
        worker.close()


def test_preview_ignores_unfinished_questions_controls_and_context():
    worker = dive.VoiceWorker()
    try:
        with patch.object(decider, "quick_answer") as tiny:
            for question in ("What is the", "Who is in the photo?", "What is on the clipboard?",
                             "What is 7 times 9?", "What is the selected text?", "Open Chrome"):
                worker.prepare_answer({"prepareAnswer": question, "answerTurn": 2})
            worker.prepare_answer({"prepareAnswer": "Define gravity", "answerTurn": 3, "history": ["private"]})
            assert worker.quick.pending is None
            tiny.assert_not_called()
    finally:
        worker.close()
