"""In-memory peer for the desktop's actual OpenAI Realtime event adapter."""
from array import array
import asyncio
import base64
import json
from pathlib import Path
import time

from halodive.live.openai import OpenAIRealtimeBackend


class Peer:
    def __init__(self, metrics):
        self.metrics = metrics
        self.events = asyncio.Queue()
        self.voiced = self.busy = self.has_frame = False
        self.silent = self.calls = 0

    async def recv(self):
        return await self.events.get()

    def emit(self, event, **kwargs):
        self.events.put_nowait(json.dumps(dict(type=event, **kwargs)))

    async def send(self, raw):
        event = json.loads(raw)
        kind = event["type"]
        if kind == "session.update":
            profile = event["session"]["audio"]["input"]
            assert profile["format"]["rate"] == 24000
            self.quiet_samples = 24 * profile["turn_detection"]["silence_duration_ms"]
        elif kind == "conversation.item.create":
            item = event["item"]
            if item["type"] == "function_call_output":
                assert json.loads(item["output"])["ok"]
                self.busy = False
                self.emit("response.done", response={"status":"completed"})
            elif any(part["type"] == "input_image" for part in item["content"]):
                self.has_frame = True
        elif kind == "input_audio_buffer.append" and not self.busy:
            samples = array("h", base64.b64decode(event["audio"], validate=True))
            for sample in samples:
                if abs(sample) >= 90:
                    if not self.voiced:
                        self.emit("input_audio_buffer.speech_started")
                        self.voiced = True
                    self.silent = 0
                elif self.voiced:
                    self.silent += 1
            if self.voiced and self.silent >= self.quiet_samples:
                assert self.has_frame
                self.voiced = False
                self.busy = True
                self.emit("input_audio_buffer.speech_stopped")
                delay = int(Path("route").read_text().split("-")[1])
                self.metrics["request"] = time.perf_counter_ns() // 1000
                asyncio.get_running_loop().call_later(delay / 1000, self.propose)

    def propose(self):
        self.metrics["proposal"] = time.perf_counter_ns() // 1000
        self.calls += 1
        self.emit("response.output_item.done", item=dict(
            type="function_call", status="completed", name="act", call_id="sim-%d" % self.calls,
            arguments=json.dumps(dict(op="scroll", x=500, y=500, dy=360))))


def backend(silence_ms, fps, metrics):
    class Simulation(OpenAIRealtimeBackend):
        async def connect(self, system, tools):
            self._ws = Peer(metrics)
            await self._send(self.session_update(system, tools))
    model = Simulation(api_key="unused", silence_ms=silence_ms)
    model.max_fps = fps
    return model
