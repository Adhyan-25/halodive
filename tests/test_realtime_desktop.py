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
