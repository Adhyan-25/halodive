"""Signed-in audio streaming, without capturing a device or starting Codex."""
import asyncio
import io
import sys
import unittest
import wave
from pathlib import Path
from unittest.mock import AsyncMock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
from chatgpt_live import ChatGPTLive, FIRST, wave_input, read_only_question
from halodive.types import Frame


class VoiceTurns(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.model = ChatGPTLive()
        self.stream = self.model.events()
        self.frame = Frame(b"fixture", 16, 16, 0, seq=1)
        await self.model.send_frame(self.frame)
        self.addAsyncCleanup(self.close_stream)

    async def close_stream(self):
        await self.stream.aclose()

    def feed(self, n, ended=False):
        for i in range(n):
            self.model.feed_phrase(b"\x10\x30" * 640, True, ended and i == n-1)

    async def event(self):
        return await asyncio.wait_for(anext(self.stream), 2)

    def test_voice_reader_excludes_mixed_requests_and_sensitive_data(self):
        self.assertTrue(read_only_question("Which product had the greatest change?"))
        for command in ("Open Chrome", "Which team won then open Notepad",
                        "What is the password?", "Explain and click on Save",
                        "Who won? Type the result", "Can you scroll down?"):
            self.assertFalse(read_only_question(command))

    async def test_reader_output_is_always_plain_text(self):
        class Reader:
            async def stream(inner, messages, **opts):
                self.assertEqual(opts["voice_reader"], "reader")
                self.assertNotIn("audio_wav", opts)
                yield '{"op":"click","x":20,"y":90}'
        self.model.provider = Reader()
        self.model.reader = "reader"
        self.model.feed_phrase(b"voice", True, True, question_pending=True)
        await self.event()
        self.model.active.transcript = "Which file was modified last?"
        self.model.active.verified.set()
        reply = await self.event()
        self.assertEqual(reply.kind, "transcript_out")
        self.assertIn("click", reply.text)
        self.assertEqual((await self.event()).kind, "turn_complete")

    async def test_unfinished_question_can_be_interrupted_before_its_transcript(self):
        self.model.reader = "reader"
        self.model.feed_phrase(b"voice", True, True, question_pending=True)
        await self.event()
        waiting = asyncio.create_task(self.event())
        await asyncio.sleep(.01)
        self.model.feed_phrase(b"new", True, True)
        self.assertEqual((await asyncio.wait_for(waiting, .25)).kind, "interrupted")
        self.assertEqual((await self.event()).kind, "activity")

    async def test_reader_can_defer_to_full_voice_planner(self):
        class Reader:
            async def stream(inner, messages, **opts):
                if opts.get("voice_reader"):
                    yield "NEED_PLANNER"
                else:
                    self.assertTrue(opts["audio_wav"].startswith(b"RIFF"))
                    yield '{"op":"reply","text":"result"}'
        self.model.provider = Reader()
        self.model.reader = "reader"
        result = await self.model.propose(bytes(1280), self.frame, {"question":"What changed?"})
        self.assertEqual(result, {"op":"reply","text":"result"})

    async def test_early_model_action_with_followup_frame(self):
        self.model.propose = AsyncMock(side_effect=[
            {"op":"scroll", "dy":360, "x":500, "y":500},
            {"op":"reply","text":"row 12"}])
        self.feed(FIRST // 1280)
        self.assertEqual((await self.event()).kind,"activity")
        call = await self.event()
        self.assertEqual(call.name, "act")
        self.feed(24, ended=True)
        newer = Frame(b"next", 16, 16, 1, seq=2)
        await self.model.send_frame(newer)
        await self.model.send_tool_result(call.call_id, call.name, {"ok":True})
        self.assertEqual((await self.event()).text, "row 12")
        self.assertEqual((await self.event()).kind, "turn_complete")
        a,b = self.model.propose.call_args_list
        self.assertTrue(a.args[2]["partial"])
        self.assertFalse(b.args[2]["partial"])
        self.assertIs(b.args[1], newer)
        self.assertGreater(len(b.args[0]), len(a.args[0]))

    async def test_confirmed_shortcut_cancels_late_model(self):
        started = asyncio.Event()
        async def slow(*args):
            started.set()
            await asyncio.Event().wait()
        self.model.propose = slow
        self.feed(24, ended=True)
        await self.event()
        result = asyncio.create_task(self.event())
        await asyncio.wait_for(started.wait(), 1)
        self.assertTrue(self.model.local_step("scroll down", True))
        self.model.shortcut_done.set()
        self.assertEqual((await result).kind,"turn_complete")
        self.assertFalse(self.model.local_step("scroll down", True))

    async def test_late_scroll_after_local_prefix_never_replays(self):
        self.feed(36)
        await self.event()
        self.assertTrue(self.model.local_step("scroll down", False))
        self.model.propose = AsyncMock(return_value={"op":"scroll","dy":360,"more":True})
        self.feed(4, ended=True)
        self.assertEqual((await self.event()).kind, "turn_complete")

    async def test_use_latest_frame_after_speech_decode_without_retry(self):
        self.model.reader = "reader"
        self.model.propose = AsyncMock(return_value={"op":"reply", "text":"Lake"})
        self.model.feed_phrase(b"voice", True, True, question_pending=True)
        await self.event()
        decoding = asyncio.Event()
        phrase = self.model.active
        wait = phrase.verified.wait

        async def signal():
            decoding.set()
            await wait()

        phrase.verified.wait = signal
        response = asyncio.create_task(self.event())
        await asyncio.wait_for(decoding.wait(), 1)
        newer = Frame(b"next", 16, 16, 1, seq=2)
        await self.model.send_frame(newer)
        phrase.transcript = "Which team won?"
        phrase.verified.set()
        self.assertEqual((await response).text, "Lake")
        self.model.propose.assert_awaited_once()
        self.assertIs(self.model.propose.await_args.args[1], newer)

    async def test_stale_frame_is_replanned(self):
        self.feed(18, ended=True)
        await self.event()
        async def plan(audio, frame, context):
            if frame is self.frame:
                await self.model.send_frame(Frame(b"next",16,16,1,seq=2))
                return {"op":"click", "x":13, "y":17}
            return {"op":"wait"}
        self.model.propose = plan
        self.assertEqual((await self.event()).kind, "turn_complete")

    def test_idle_silence_stays_local_and_wav_is_mono(self):
        for _ in range(100):
            self.model.feed_phrase(bytes(1280), False, True)
        self.assertTrue(self.model.queue.empty())
        self.assertEqual(len(self.model.lead),12800)
        with wave.open(io.BytesIO(wave_input(bytes(32000)))) as source:
            self.assertEqual((source.getframerate(),source.getnchannels(),source.getnframes()), (16000,1,16000))
