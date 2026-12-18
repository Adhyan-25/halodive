"""Measure a direct vision request on a generated table, without desktop capture."""
import argparse
import base64
import io
import os
from pathlib import Path
import re
from statistics import mean, median
from contextlib import contextmanager
import sys

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
import planner


def table():
    image = Image.new("RGB", (640, 300), "white")
    draw = ImageDraw.Draw(image)
    font = ImageFont.load_default(size=28)
    rows = [("Team", "Before", "After"), ("Pine", "20", "30"),
            ("Lake", "10", "80"), ("Ocean", "40", "45")]
    for index, row in enumerate(rows):
        for x, cell in zip((42, 267, 468), row):
            draw.text((x, 28 + 66 * index), cell, font=font, fill="black")
    buf = io.BytesIO()
    image.save(buf, "JPEG", quality=90)
    return base64.b64encode(buf.getvalue()).decode("ascii")


def measure(provider, model, runs, simulated=False):
    key = "" if provider == "Ollama" else "fixture" if simulated else os.environ.get("OPENAI_API_KEY")
    if provider == "OpenAI" and not key:
        raise SystemExit("Set OPENAI_API_KEY in your environment before using OpenAI.")
    image = table()
    times = []
    for trial in range(runs):
        req = dict(provider=provider, model=model, key=key, mode="Guide",
                   text="Which team had the largest gain? Answer with only the team name.",
                   _api_timing=times.append)
        reply = planner.next_step(req, image, [])
        if reply.get("op") != "done" or not re.fullmatch(r"lake[.!]?", reply.get("text", "").strip(), re.I):
            raise SystemExit("Trial %d failed the answer check. No median reported." % (trial + 1))
        name = "Synthetic GPT API" if simulated else provider
        print(f"{name} {model} trial {trial + 1}: {times[-1]:.1f} ms", flush=True)
    print(f"Mean: {mean(times):.1f} ms | Median: {median(times):.1f} ms ({runs} correct answers)")
    return times


# Equal weight for the four response budgets in the original sweep.
AVERAGE_DELAY_MS = mean((100, 250, 500, 1000))


@contextmanager
def simulated_api(delay_ms=AVERAGE_DELAY_MS):
    """Exercise the HTTP client on loopback. The peer supplies the answer and delay."""
    import json
    import threading
    import time
    from http.server import BaseHTTPRequestHandler, HTTPServer
    from unittest.mock import patch

    class Peer(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            if (self.path != "/v1/chat/completions" or body["model"] != "fixture" or
                    body["messages"][-1]["content"][-1]["type"] != "image_url"):
                self.send_error(400)
                return
            time.sleep(self.server.delay_ms / 1000)
            answer = json.dumps(self.server.proposal)
            payload = json.dumps({"choices": [{"message": {"content": answer}}]}).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            self.wfile.write(payload)

    with HTTPServer(("127.0.0.1", 0), Peer) as server:
        endpoint = f"http://127.0.0.1:{server.server_port}/v1/chat/completions"
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            with patch.dict(planner.ENDPOINTS, OpenAI=endpoint):
                server.delay_ms = delay_ms
                server.proposal = {"op": "done", "text": "Lake"}
                yield server
        finally:
            server.shutdown()
            thread.join()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--provider", choices=["Ollama", "OpenAI", "simulation"], default="Ollama")
    parser.add_argument("--model")
    parser.add_argument("--runs", type=int, default=3)
    args = parser.parse_args()
    if not 1 <= args.runs <= 50:
        parser.error("Choose 1 to 50 runs.")
    if args.provider == "simulation":
        with simulated_api():
            print(f"Assumed service delay: {AVERAGE_DELAY_MS} ms")
            measure("OpenAI", "fixture", args.runs, simulated=True)
    elif not args.model:
        parser.error("Choose a model with --model.")
    else:
        measure(args.provider, args.model, args.runs)
