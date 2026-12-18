"""Run a desktop Live session with no socket, audio device or OS automation."""
import asyncio
import base64
import io
import sys
import unittest
from pathlib import Path

from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
import realtime
from halodive.live.base import LiveEvent
from halodive.live.fake import FakeLiveBackend


class Duplex(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.server = FakeLiveBackend()
        self.server.max_fps = 100
        self.input = asyncio.Queue()
        self.events = asyncio.Queue()
        self.session = realtime.Session(self.server, lambda k, **d: self.events.put_nowait((k, d)))
        self.job = asyncio.create_task(self.session.run(self.input.get))
        await self.expect("ready")

    async def asyncTearDown(self):
        await self.input.put({"kind":"stop"})
        await asyncio.wait_for(self.job, 2)
        self.assertFalse(self.session.pending)

    async def expect(self, kind):
        k, event = await asyncio.wait_for(self.events.get(), 2)
        self.assertEqual(k, kind)
        return event

    async def frame(self, n):
        buf = io.BytesIO()
        Image.new("RGB", (4, 5), (n * 50, 30, 2)).save(buf, format="JPEG")
        await self.input.put(dict(kind="frame", seq=n, ms=n * 30, image=base64.b64encode(buf.getvalue())))
        for _ in range(100):
            if self.session.seq == n:
                return
            await asyncio.sleep(.01)
        self.fail("Frame was blocked")

    async def test_local_cache_does_not_throttle_post_action_frame(self):
        from chatgpt_live import ChatGPTLive
        model = ChatGPTLive()
        model.max_fps = 0.1
        session = realtime.Session(model)
        sender = asyncio.create_task(session.send_frames())
        try:
            for n in (1, 2):
                buf = io.BytesIO()
                Image.new("RGB", (4, 5), (n * 50, 30, 2)).save(buf, format="JPEG")
                model.captured.clear()
                session.latest = dict(seq=n, ms=n * 30, image=base64.b64encode(buf.getvalue()))
                session.frames.set()
                await asyncio.wait_for(model.captured.wait(), 1)
                self.assertEqual(session.seq, n)
        finally:
            sender.cancel()
            await asyncio.gather(sender, return_exceptions=True)

    async def test_audio_and_screen_continue_during_action(self):
        await self.frame(1)
        ev = LiveEvent("tool_call", call_id="first", name="act", args={"op":"scroll","dy":360})
        await self.server.q.put(ev)
        await self.server.q.put(ev)
        self.assertEqual((await self.expect("action"))["seq"], 1)
        await self.input.put(dict(kind="audio", pcm=base64.b64encode(b"\x00\x35"*640)))
        await self.expect("listening")
        await self.frame(2)
        self.assertIn("first", self.session.pending)
        self.assertFalse(self.server.results)
        await self.input.put(dict(kind="result", id="first", ok=True))
        for _ in range(100):
            if self.server.results:
                break
            await asyncio.sleep(.01)
        self.assertEqual(self.server.results, [("act", {"ok":True})])
        self.assertTrue(self.events.empty())

    async def test_interruption_cancels_only_current_tool(self):
        await self.frame(1)
        await self.server.q.put(LiveEvent("tool_call",call_id="a",name="act",args={"op":"click","x":60,"y":60}))
        await self.expect("action")
        await self.server.q.put(LiveEvent("interrupted"))
        self.assertEqual((await self.expect("cancel"))["id"], "a")
        await self.input.put(dict(kind="result", id="a", ok=True))
        await self.server.q.put(LiveEvent("transcript_in",text="Stop listening.",final=True))
        await self.expect("stop")
        self.assertFalse(self.server.results)

    async def test_early_clause_before_final_audio_is_not_repeated(self):
        await self.server.q.put(LiveEvent("activity",active=True))
        await self.expect("listening")
        await self.server.q.put(LiveEvent("transcript_in", text="Open Chrome then type ",final=False))
        await self.expect("heard")
        action = await self.expect("action")
        self.assertEqual(action["words"], "open chrome")
        await self.input.put(dict(kind="result",id=action["id"],ok=True))
        await self.server.q.put(LiveEvent("transcript_in",text="Open Chrome then type example.org",final=True))
        await self.expect("heard")
        await self.server.q.put(LiveEvent("tool_call",call_id="repeated",name="spoken",args={"words":"open Chrome"}))
        for _ in range(100):
            if self.server.results:
                break
            await asyncio.sleep(.01)
        self.assertEqual(self.server.results,[("spoken",{"ok":True})])
        self.assertTrue(self.events.empty())

    def test_full_access_matches_original_speech(self):
        self.assertEqual(realtime.spoken_clause("open obs studio","Open OBS Studio",True),"Open OBS Studio")
        self.assertIsNone(realtime.spoken_clause("open obs studio","Do not open OBS Studio",True))
        self.assertIsNone(realtime.shortcut("type open Chrome then press enter"))
        self.assertIsNone(realtime.shortcut("open Chrome"))
        self.assertEqual(realtime.backend(dict(provider="OpenRouter",key="fixture")).max_fps,4)

    def test_navigation_requires_finished_words_or_an_explicit_boundary(self):
        for text in ("zoom in", "next tab then", "type next tab then press enter",
                     "do not zoom in then read", "previous tab or next tab", "zoom into the picture"):
            self.assertIsNone(realtime.shortcut(text))
        self.assertEqual(realtime.shortcut("please previous tab then read the title"), "previous tab")
        self.assertIsNone(realtime.navigation_key("ctrl+shift+t"))
        self.assertIsNone(realtime.navigation_key("ctrl+alt+tab"))

    async def test_tab_and_zoom_run_before_model_and_never_replay_a_key(self):
        await self.frame(1)
        for i, (words, chord) in enumerate((("next tab","ctrl+tab"), ("previous tab","shift+control+tab"),
                                             ("zoom in","ctrl+equals"), ("zoom out","control+-"),
                                             ("next tab","control+tab"))):
            await self.server.q.put(LiveEvent("activity", active=True))
            await self.expect("listening")
            partial = i % 2 == 0
            phrase = words + (" then read the heading" if partial else ".")
            await self.server.q.put(LiveEvent("transcript_in", text=phrase, final=not partial))
            await self.expect("heard")
            action = await self.expect("action")
            self.assertEqual(action["words"], words)
            # Model echo arrives while the desktop is still handling the command.
            await self.server.q.put(LiveEvent("tool_call", call_id=str(i), name="act",
                                              args={"op":"press","keys":chord}))
            await self.input.put(dict(kind="result", id=action["id"], ok=i != 2))
            async with asyncio.timeout(2):
                while len(self.server.results) <= i:
                    await asyncio.sleep(.005)
            self.assertEqual(self.server.results[-1], ("act", {"ok": i != 2}))
            self.assertTrue(self.events.empty())

    async def test_late_transcript_never_repeats_model_action(self):
        await self.frame(1)
        await self.server.q.put(LiveEvent("activity", active=True))
        await self.expect("listening")
        await self.server.q.put(LiveEvent("tool_call", call_id="earlier", name="act",
                                          args={"op":"press","keys":"ctrl+tab"}))
        action = await self.expect("action")
        await self.input.put(dict(kind="result", id=action["id"], ok=True))
        async with asyncio.timeout(2):
            while self.session.calls:
                await asyncio.sleep(.005)
        await self.server.q.put(LiveEvent("transcript_in", text="Next tab", final=True))
        await self.expect("heard")
        self.assertFalse(self.session.early)
        self.assertTrue(self.events.empty())

    async def test_one_spoken_clause_cannot_be_replayed(self):
        self.assertIsNone(realtime.spoken_clause("open Chrome","Do not open Chrome"))
        self.assertIsNone(realtime.spoken_clause("open cmd","open cmd"))
        await self.server.q.put(LiveEvent("transcript_in",text="Open Chrome then type google dot com.",final=True))
        await self.expect("heard")
        for i in ("x", "y"):
            await self.server.q.put(LiveEvent("tool_call",call_id=i,name="spoken",args={"words":"open Chrome"}))
        self.assertEqual((await self.expect("action"))["words"], "open chrome")
        await self.input.put(dict(kind="result",id="x",ok=True))
        for _ in range(100):
            if len(self.server.results)==2:
                break
            await asyncio.sleep(.01)
        self.assertEqual([r["ok"] for _, r in self.server.results], [True,False])
        self.assertTrue(self.events.empty())
