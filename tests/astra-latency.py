"""Instrument only the disposable runtime. Never forward a non-scroll to WPF."""
import asyncio
import json
import io
from PIL import Image
from pathlib import Path
import sys
import time

import bench_realtime as live
import chatgpt_live

now = lambda: time.perf_counter_ns() // 1000
start = now()
original = chatgpt_live.ChatGPTLive.propose
request = chatgpt_live.chatgpt.CodexClient.request
final_requests = set()
waiting_turns = set()


async def trace_request(client, method, params, *args, **kw):
    response = await request(client, method, params, *args, **kw)
    if method == "thread/start":
        with Path("models.csv").open("a") as out:
            print(params.get("model"), now(), sep=",", file=out)
        with Path("tiers.csv").open("a") as out:
            print(params.get("serviceTier"), response.get("serviceTier"), sep=",", file=out)
    if method == "turn/start" and asyncio.current_task() in final_requests:
        waiting_turns.add(response["turn"]["id"])
        Path("inflight").write_text(str(now()))
    if method == "turn/interrupt" and params["turnId"] in waiting_turns:
        waiting_turns.discard(params["turnId"])
        Path("cancel-ack").write_text(str(now()))
    return response


chatgpt_live.chatgpt.CodexClient.request = trace_request
metrics = {}
sequence = Path("local-sequence").exists()
if sequence:
    async def offline(self, system, tools):
        pass
    chatgpt_live.ChatGPTLive.connect = offline


async def measured(self, audio, frame, context):
    if sequence:
        # No provider or tool proposals. Only local recognition may act.
        await asyncio.sleep(2)
        return {"op":"wait"}
    if Path("warm-only").exists() and Path("pixels.csv").exists():
        Path("unexpected-proposal").touch()
        raise ValueError("unexpected model request for a local scroll")
    if not Path("chrome-test").exists() and not (500 <= frame.width <= 580 and 300 <= frame.height <= 400):
        raise ValueError("fixture dimensions")
    requested = now()
    interrupt = Path("route").read_text() == "interrupt" and not context["partial"] and not Path("inflight").exists()
    if interrupt:
        final_requests.add(asyncio.current_task())
    if Path("route").read_text() == "color":
        with Image.open(io.BytesIO(frame.jpeg)) as img:
            r, g, b = img.convert("RGB").resize((1,1)).getpixel((0,0))
            with Path("frames.csv").open("a") as out:
                print(requested, frame.seq, r, g, b, sep=",", file=out)
    try:
        action = await original(self, audio, frame, context)
    except asyncio.CancelledError:
        if interrupt:
            Path("aborted").write_text(str(now()))
        raise
    except Exception as exc:
        labels = ["service tier", "service_tier", "default", "not supported", "invalid", "plan", "usage limit",
                  "request limit", "401", "400", "429", "403", "Codex error", "turn/start", "timeout", "audio"]
        Path("provider-error").write_text(type(exc).__name__ + " " + ", ".join(
            label for label in labels if label.lower() in str(exc).lower()))
        raise
    finally:
        final_requests.discard(asyncio.current_task())
    returned = now()
    with Path("responses.jsonl").open("a") as log:
        print(json.dumps(dict(request=requested, response=returned, partial=context["partial"],
                              seconds=len(audio)/32000, op=action.get("op"))), file=log)
    if action.get("op") == "scroll" and 0 < action.get("dy",0) <= 2400:
        metrics.update(request=requested, proposal=returned)
    return action


def emit(kind, **values):
    if kind in ("stop","error") and not Path("failure").exists():
        Path("failure").write_text("Worker event " + kind)
    if kind == "ready":
        Path("ready").write_text(str(round((now()-start)/1000)))
    if kind == "listening":
        if Path("chrome-test").exists():
            with Path("onsets").open("a") as log:
                print(now(), file=log)
        metrics.clear()
    if kind == "action":
        if Path("route").read_text() == "interrupt" and values.get("words") != "scroll down":
            raise ValueError("only a locally verified replacement scroll is allowed")
        if sequence:
            words = values.get("steps", [values.get("words")])
            if words not in (["scroll down"],["scroll down","scroll down"]):
                raise ValueError("only local down scrolls allowed")
            Path("timing").write_text(json.dumps({"dispatch":now()}))
            return live.write(kind, **values)
        if values.get("steps") or Path("route").read_text() in {"color", "reason", "chrome-question"}:
            raise ValueError("No input allowed in a color test")
        a = values.get("proposal", {})
        if values.get("words") != "scroll down" and not (a.get("op") == "scroll" and 0 < a.get("dy",0) <= 2400):
            raise ValueError("blocked action")
        if "dispatch" in metrics:
            raise ValueError("duplicate scroll")
        metrics["dispatch"] = now()
        Path("timing").write_text(json.dumps(metrics))
    if kind == "interrupted":
        with Path("interrupts").open("a") as log:
            print(now(), file=log)
    if kind == "reply" and Path("route").read_text() == "interrupt":
        Path("failure").write_text("Interrupted voice request still replied")
    if kind == "reply" and Path("route").read_text() == "color":
        color = values["text"].strip(" .!?\n*").lower()
        Path("answer").write_text((color if color in {"blue","red"} else "other") + "," + str(now()))
    live.write(kind, **values)


class Bench(live.Session):
    def prefix(self, text, final=False):
        if Path("simulation").exists():
            return
        # Force real GPT inference for single-command timing only.
        if Path("route").read_text() != "astra" and not Path("model-only").exists():
            super().prefix(text, final)

    def __init__(self, model, **kw):
        super().__init__(model, emit=emit, **kw)
        original_events = model.events
        async def events():
            async for event in original_events():
                yield event
                if event.kind == "turn_complete":
                    Path("complete").touch()
        model.events = events


live.Session = Bench
chatgpt_live.ChatGPTLive.propose = measured
try:
    config = json.loads(sys.stdin.buffer.readline())
    if Path("simulation").exists():
        import realtime_sim
        if config.get("provider") != "OpenAI" or config.get("key"):
            raise ValueError("expected offline simulation only")
        live.backend = lambda config: realtime_sim.backend(live.TURN_SILENCE_MS, live.DESKTOP_FPS, metrics)
    elif config.get("provider") != "ChatGPT" or config.get("key"):
        raise ValueError("expected plan only")
    asyncio.run(live.main(config))
except Exception as e:
    Path("failure").write_text(type(e).__name__ + (" " + str(e)[:75] if type(e) is ValueError else ""))
    live.write("error")
