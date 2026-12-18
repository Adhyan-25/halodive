"""Isolated Windows speech routing and response freshness checks."""
import asyncio
import sys
import unittest
from pathlib import Path
from unittest.mock import AsyncMock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
import realtime
from chatgpt_live import ChatGPTLive
from halodive.types import Frame


class VoiceRouting(unittest.IsolatedAsyncioTestCase):
    async def close_events(self, events):
        await events.aclose()

    def setUp(self):
        self.voice = ChatGPTLive()
        self.out = asyncio.Queue()
        self.session = realtime.Session(self.voice, lambda k, **d: self.out.put_nowait((k, d)))
        self.session.last_turn = 1
        self.voice.accept_local = True

    def test_final_uses_normal_windows_commands(self):
        classify = realtime.local_steps
        for text in ("page up", "previous tab", "zoom in", "scroll down a little", "go back",
                     "find on page", "press control t", "open VLC", "refresh", "open VS Code",
                     "reopen last closed tab","what is 6 times 7"):
            self.assertEqual(classify(text, "chrome"), [text.lower()])
        self.assertEqual(classify("open Chrome then type google dot com then press enter.", "notepad"),
                         ["open chrome", "type google.com", "press enter"])
        self.assertEqual(classify("again", "notepad"), [])
        self.assertEqual(classify("again", "notepad", recent_scroll=True), ["again"])
        self.assertEqual(classify("show downloads", "notepad"), [])
        self.assertEqual(classify("Could you click the Star button?", "editor", exact_target=True),
                         ["Could you click the Star button?"])
        self.assertEqual(classify("open Chrome then delete this","notepad"), [])
        self.assertEqual(realtime.shortcut("open Chrome then delete this"), "open chrome")
        for text in ("do not scroll down", "if I say scroll down", "scroll down unless I say stop",
                     "type open Chrome then press enter",
                     "scroll down and explain the menu", "open powershell", 'say "scroll down"'):
            self.assertEqual(classify(text, "notepad"), [])
            self.assertIsNone(realtime.shortcut(text))

    async def action(self):
        while True:
            kind, data = await asyncio.wait_for(self.out.get(), 1)
            if kind == "action":
                return data

    async def result(self, event, ok):
        self.session.pending[event["id"]].set_result({"ok":ok})
        await asyncio.sleep(.01)

    async def test_early_tail_once_after_first_result(self):
        self.session.prefix("Open Chrome then type")
        first = await self.action()
        self.assertEqual(first["words"], "open chrome")
        msg = dict(text="Open Chrome then type google dot com then press enter", turn=1)
        self.session.verify(1, msg)
        await self.result(first, True)
        second = await self.action()
        self.assertEqual(second["steps"], ["type google.com","press enter"])
        self.assertFalse(self.voice.shortcut_done.is_set())
        await self.result(second, True)
        self.assertTrue(self.voice.shortcut_done.is_set())
        self.assertFalse(self.session.pending)

    async def test_rejection_prevents_follow_up(self):
        self.session.prefix("Open Chrome then type")
        first = await self.action()
        self.session.verify(1, dict(text="open chrome then type google dot com"))
        await self.result(first, False)
        self.assertTrue(self.voice.shortcut_done.is_set())
        self.assertFalse(self.session.pending)
        self.assertEqual(self.out.get_nowait()[0],"heard")
        self.assertTrue(self.out.empty())

    async def test_explicit_repeat_preserves_the_completed_first_result(self):
        self.session.prefix("Scroll down then scroll")
        first = await self.action()
        await self.result(first, True)
        self.session.verify(1,dict(text="scroll down then scroll down"))
        second = await self.action()
        self.assertEqual(second["words"],"scroll down")
        self.assertNotEqual(first["id"],second["id"])
        await self.result(second, True)
        self.assertTrue(self.voice.shortcut_done.is_set())
        self.assertFalse(self.session.pending)

    async def test_stop_does_not_wait_for_any_queued_turn(self):
        self.assertFalse(self.session.verify(4,dict(text="Stop listening.")))
        self.assertEqual(self.out.get_nowait()[0],"stop")

    async def test_cancel_before_activity_suppresses_only_that_request(self):
        await self.voice.send_frame(Frame(b"fixture",8,8,0,seq=1))
        self.voice.propose = AsyncMock(return_value={"op":"reply","text":"new answer"})
        self.voice.feed_phrase(b"old",True,True)
        self.assertTrue(self.session.verify(1,dict(text="Cancel task.")))
        self.voice.feed_phrase(b"new",True,True)
        events = self.voice.events()
        self.addAsyncCleanup(self.close_events, events)
        self.assertEqual([ (await anext(events)).kind for _ in range(3)],
                         ["activity","interrupted","activity"])
        self.assertEqual((await anext(events)).text, "new answer")
        self.assertEqual(self.voice.propose.await_count, 1)
        self.assertEqual(self.voice.propose.await_args.args[0], b"new")

    async def test_new_speech_cancels_pending_action_and_discards_its_tail(self):
        await self.voice.send_frame(Frame(b"fixture",8,8,0,seq=1))
        self.session.seq = 1
        self.session.last_turn = 0
        self.voice.propose = AsyncMock(side_effect=[
            {"op":"scroll","dy":300,"more":True}, {"op":"reply","text":"new answer"}])
        events = asyncio.create_task(self.session.events())
        try:
            self.voice.feed_phrase(b"old",True,True)
            first = await self.action()
            self.voice.feed_phrase(b"new",True,True)
            kind, data = await asyncio.wait_for(self.out.get(), 1)
            self.assertEqual((kind,data["id"]), ("cancel",first["id"]))
            for expected in ["interrupted","listening","partial","reply"]:
                kind, data = await asyncio.wait_for(self.out.get(), 1)
                self.assertEqual(kind,expected)
            self.assertEqual(data["text"],"new answer")
            self.assertFalse(self.session.pending or self.voice.results)
            self.assertFalse(self.voice.history[:-1])
        finally:
            events.cancel()
            await asyncio.gather(events, return_exceptions=True)

    async def test_app_launch_can_finish_before_followup(self):
        await self.voice.send_frame(Frame(b"fixture",8,8,0,seq=1))
        self.session.last_turn = 0
        self.session.verify(1,dict(text="open Chrome"))
        self.session.verify(2,dict(text="type google dot com",app="notepad"))
        events = asyncio.create_task(self.session.events())
        try:
            self.voice.feed_phrase(b"app",True,True)
            first = await self.action()
            self.voice.feed_phrase(b"followup",True,True)
            inbound = asyncio.Queue()
            inbound.put_nowait(dict(kind="result",id=first["id"],ok=True,app="chrome"))
            inbound.put_nowait(None)
            await self.session.receive(inbound.get)
            second = await self.action()
            self.assertEqual(second["words"], "type google.com")
            await self.result(second, True)
        finally:
            events.cancel()
            await asyncio.gather(events, return_exceptions=True)

    async def test_replan_answer_after_color_change(self):
        first = Frame(b"red",8,8,0,seq=1)
        second = Frame(b"blue",8,8,1,seq=2)
        await self.voice.send_frame(first)
        async def read_color(audio, frame, context):
            if frame is first:
                await self.voice.send_frame(second)
            return {"op":"reply","text":frame.jpeg.decode()}
        self.voice.propose = read_color
        self.voice.feed_phrase(bytes(6400),True,True)
        events = self.voice.events()
        self.addAsyncCleanup(self.close_events, events)
        self.assertEqual((await anext(events)).kind, "activity")
        self.assertEqual((await anext(events)).text, "blue")

    async def test_transient_failure_does_not_kill_followups(self):
        await self.voice.send_frame(Frame(b"image",8,8,0,seq=1))
        self.voice.propose = AsyncMock(side_effect=[ValueError("bad JSON"),{"op":"reply","text":"ready"}])
        for _ in range(2):
            self.voice.feed_phrase(bytes(6400),True,True)
        events = self.voice.events()
        self.addAsyncCleanup(self.close_events, events)
        self.assertEqual((await anext(events)).kind,"activity")
        self.assertIn("Listening", (await anext(events)).text)
        self.assertEqual((await anext(events)).kind,"turn_complete")
        self.assertEqual((await anext(events)).kind,"activity")
        self.assertEqual((await anext(events)).text,"ready")

    async def test_new_screen_and_endpoint_cancel_partial(self):
        await self.endpoint_test(True)

    async def test_same_screen_and_endpoint_cancel_partial(self):
        await self.endpoint_test(False)

    async def endpoint_test(self, changed):
        started = asyncio.Event()
        cancelled = asyncio.Event()
        await self.voice.send_frame(Frame(b"red",8,8,0,seq=1))
        async def plan(audio, frame, context):
            if context["partial"]:
                started.set()
                try:
                    await asyncio.Event().wait()
                finally:
                    cancelled.set()
            return {"op":"reply","text":frame.jpeg.decode()}
        self.voice.propose = plan
        for _ in range(33):
            self.voice.feed_phrase(bytes(1280), True, False)
        events = self.voice.events()
        self.addAsyncCleanup(self.close_events, events)
        self.assertEqual((await anext(events)).kind,"activity")
        result = asyncio.create_task(anext(events))
        await asyncio.wait_for(started.wait(),1)
        if changed:
            await self.voice.send_frame(Frame(b"blue",8,8,1,seq=2))
        self.voice.feed_phrase(bytes(6400),True,True)
        self.assertEqual((await asyncio.wait_for(result,1)).text,"blue" if changed else "red")
        self.assertTrue(cancelled.is_set())

    async def test_queued_verification_stays_with_its_own_turn(self):
        self.session.verify(2,dict(text="scroll down"))
        self.assertFalse(self.session.heard)
        self.assertEqual(self.session.verifications.pop(2)["text"], "scroll down")
        self.assertTrue(self.out.empty())
