"""Time local title reading with generated windows. No microphone or desktop access."""
import base64
import io
import statistics
import sys
import time
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
from planner import next_step


def frame(title):
    image = Image.new("RGB", (640, 300), "white")
    draw = ImageDraw.Draw(image)
    draw.text((30, 28), title, font=ImageFont.load_default(size=38), fill="black")
    draw.text((30, 129), "Draft for review", font=ImageFont.load_default(size=19), fill="black")
    buf = io.BytesIO()
    image.save(buf, format="JPEG", quality=58)
    return base64.b64encode(buf.getvalue()).decode("ascii")


def main():
    request = dict(mode="Background", live=True, model="qwen3-vl:2b", provider="Ollama",
                   text="What is the document title?")
    samples = []
    for title in ("Atlas", "Weekly Report", "Flight Log", "Travel Notes", "Winter Plans", "Meeting Agenda"):
        image = frame(title)
        start = time.perf_counter()
        answer = next_step(request, image, [])
        elapsed = time.perf_counter() - start
        if answer.get("op") != "done" or answer.get("text", "").strip() != title:
            raise SystemExit(f"Incorrect title for {title}. No median reported.")
        print(f"{title}   {elapsed:.3f} s", flush=True)
        samples.append(elapsed)
    print(f"Median excluding warm-up   {statistics.median(samples[1:]):.3f} s")


if __name__ == "__main__":
    main()
