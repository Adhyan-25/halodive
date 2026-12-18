"""Disposable worker for the Windows speech-to-pixels benchmark only."""
import asyncio
import base64
import json
import os
from pathlib import Path
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, HTTPServer
from types import SimpleNamespace

import bench_engine as engine
import planner
from halodive.providers import chatgpt
from halodive.types import Frame, Message


class FixtureAPI(BaseHTTPRequestHandler):
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        content = body["messages"][-1]["content"]
        if (self.path != "/v1/chat/completions" or self.headers.get("Authorization") != "Bearer fixture-only"
                or not content[1]["image_url"]["url"].startswith("data:image/jpeg;base64,")):
            self.send_error(400)
            return
        time.sleep(self.server.delay)
        result = dict(op="scroll", x=500, y=500, dy=360)
        data = json.dumps({"choices": [{"message": {"content": json.dumps(result)}}]}).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, *args):
        pass


def mark(label):
    events[label] = time.perf_counter_ns() // 1000


async def get_action(text, image):
    messages = [
        Message("system", planner.POLICY + "\nReturn exactly one compact JSON object as the only string in "
                "the lines array of halodive_commands. No Markdown, line breaks or extra commands."),
        Message("user", json.dumps(dict(request=text, spoken_language="en", mode="Background",
                                        previous=[], history=[]))),
    ]
    frame = Frame(base64.b64decode(image, validate=True), 520, 320, 0.0)
    stream = provider.stream(messages, images=[frame])
    try:
        async for part in stream:
            if part.strip():
                return json.loads(str(part))
    finally:
        await stream.aclose()
    raise ValueError("No model proposal")


def propose(req, image, previous):
    if previous:
        raise ValueError("Only one step permitted")
    mark("request")
    if route == "terra":
        proposed = runner.run(get_action(req["text"], image))
    elif route == "terra-cold":
        proposed = planner.next_step(req, image, [])
    elif route == "openai":
        proposed = planner.next_step(dict(req, provider="OpenAI", key=os.environ["OPENAI_API_KEY"]), image, [])
    else:
        server.delay = int(route.split("-")[1]) / 1000
        proposed = planner.next_step(dict(req, provider="OpenAI-compatible", model="fixture",
                                          endpoint=f"http://127.0.0.1:{server.server_port}/v1",
                                          key="fixture-only"), image, [])
    checked = engine.check(proposed, (520, 320), "Background", model=True)
    if checked["op"] != "scroll" or not 0 < checked["dy"] <= 2400:
        raise ValueError("Fixture accepts only down scrolls")
    mark("proposal")
    return proposed


def deliver(self, action, mode):
    if (self.handle != target["hwnd"] or mode != "Background" or action["op"] != "scroll"
            or not 0 < action["dy"] <= 2400 or "dispatch" in events):
        raise ValueError("Fixture scope changed")
    mark("dispatch")
    original_delivery(self, action, mode)


original_delivery = engine.Window.deliver
engine.Window.deliver = deliver
original_interpret = engine.interpret
engine.should_stream_window_actions = lambda req: False
engine.next_step = propose
server = HTTPServer(("127.0.0.1", 0), FixtureAPI)
threading.Thread(target=server.serve_forever, daemon=True).start()
target = json.loads(Path("fixture.json").read_text())
runner = asyncio.Runner()
provider = chatgpt.create("gpt-6.1-terra", SimpleNamespace(data_dir=str(Path.cwd() / "empty")))
simulation = Path("simulation").exists()
if Path("terra-fast").exists():
    original_request = chatgpt.CodexClient.request

    async def fast_request(self, method, params, *args, **kwargs):
        if method == "thread/start":
            params = dict(params, serviceTier="priority")
        reply = await original_request(self, method, params, *args, **kwargs)
        if method == "thread/start" and reply.get("serviceTier") != "priority":
            raise ValueError("Fast not available")
        return reply

    chatgpt.CodexClient.request = fast_request
try:
    for line in sys.stdin.buffer:
        if not line.strip():
            continue
        req = json.loads(line)
        if "preparePlanner" in req:
            if simulation:
                continue
            started = time.perf_counter()
            runner.run(provider.warm())
            client = runner.run(provider._client())
            if (client.account or {}).get("type") not in {"chatgpt", "chatgptAuthTokens"}:
                raise ValueError("ChatGPT sign-in unavailable")
            Path("ready").write_text(str(round(1000 * (time.perf_counter() - started))))
            continue
        if "prepareAnswer" in req:
            continue
        events = {}
        mark("recognized")
        route = Path("route").read_text().strip()
        if simulation or route in {"astra", "astra-chain", "hybrid"}:
            action = json.loads(req.get("realtimeAction") or "{}")
            if (req["text"] == "Realtime action" and action.get("op") == "scroll"
                    and 0 < action.get("dy",0) <= 2400):
                accepted = True
            else:
                accepted = not action and req["text"] == "scroll down"
            stamps = json.loads(Path("timing").read_text())
            events = {"recognized":stamps.get("request",stamps["dispatch"]),
                      **{k:v for k,v in stamps.items() if k != "dispatch"}}
        else:
            accepted = req["text"].lower().strip(" .!?") == "scroll down"
        if (any(req.get(k) != v for k, v in target.items()) or not req.get("live")
                or req.get("mode") != "Background" or req.get("provider") != ("OpenAI" if simulation else "ChatGPT")
                or req.get("key") or req.get("model") != provider.model
                or not accepted):
            raise ValueError("Unexpected fixture request or transcript")
        if simulation and route not in {"rtc-100","rtc-250","rtc-500","rtc-1000"}:
            raise ValueError("Unexpected simulated delay")
        if not simulation and route not in {"local", "terra", "terra-cold", "api-0", "api-500", "openai", "astra", "astra-chain", "hybrid", "sequence", "interrupt"}:
            raise ValueError("Unknown benchmark")
        engine.interpret = original_interpret if route in {"local","astra","astra-chain","hybrid","sequence","interrupt"} else lambda *a, **kw: None
        # Route this one spoken command through a bounded visual proposal.
        # Stop after the first delivered step, before any further inference.
        class Finished(Exception):
            pass
        def report(kind, text, **extra):
            engine_report(kind, text, **extra)
            if kind == "step":
                raise Finished
        engine_report = engine.tell
        engine.tell = report
        try:
            engine.run(req)
        except Finished:
            pass
        finally:
            engine.tell = engine_report
        if "dispatch" not in events:
            raise ValueError("Scroll missing")
        with open("stages.jsonl", "a") as out:
            print(json.dumps(dict(route=route, **events)), file=out)
        if route == "sequence" and Path("hold-next").exists():
            # Leave the first real scroll in flight. The app must cancel the
            # worker rather than completing the second step on the old task.
            Path("hold-next").unlink()
            Path("blocked").touch()
            time.sleep(12)
        engine.tell("done", "Finished", reusable=True)
except Exception as exc:
    error = type(exc).__name__
    if isinstance(exc, (ValueError, chatgpt.ProviderError)):
        error += " " + str(exc)[:175]
    Path("failure").write_text(error)
    engine.tell("error", "Benchmark stopped")
finally:
    runner.run(chatgpt.close_all())
    runner.close()
    server.server_close()
