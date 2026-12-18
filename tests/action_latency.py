"""Windows-only synthetic request-to-effect benchmark. Never inject global input."""
import argparse
import base64
import csv
import ctypes as c
from ctypes import wintypes as w
import io
import os
from statistics import mean
import time

from PIL import Image, ImageDraw, ImageFont

from api_latency import AVERAGE_DELAY_MS, simulated_api, planner
from dive import check
from packets import DrivePackets, VIRTUAL_KEYS
from windows import Window, user


SIZE = (640, 400)
FONT = ImageFont.load_default(size=24)
START = (2, 2, 4, 0, 0, 4, 4, 0, 8, 0, 0, 0, 0, 0, 0, 0)
ARROWS = ("left", "down", "right", "up")


def slide(board, key):
    result = list(board)
    for line in range(4):
        indices = [4 * line + i if key in ("left", "right") else 4 * i + line for i in range(4)]
        if key in ("right", "down"):
            indices.reverse()
        values = [board[i] for i in indices if board[i]]
        merged = []
        while values:
            n = values.pop(0)
            if values and n == values[0]:
                n += values.pop(0)
            merged.append(n)
        for i, value in zip(indices, merged + [0] * 4):
            result[i] = value
    return tuple(result)


class VirtualPointer(DrivePackets):
    """Keep the real normalization and path builder, replacing only SendInput."""
    def _desktop_bounds(self):
        return 0, 0, *SIZE

    def _inject_batch(self, inputs):
        point = inputs[-1].mi
        self.position = (round(point.dx * 639 / 65535), round(point.dy * 399 / 65535))


class Fixture:
    def __init__(self, handle):
        self.target = Window(dict(hwnd=handle, pid=os.getpid()))
        assert self.target.size == SIZE
        self.board = START
        self.cursor = (32, 365)
        self.output = ""
        self.top = 1

    def render(self, task):
        image = Image.new("RGB", SIZE, "white")
        draw = ImageDraw.Draw(image)
        if task == "tiles":
            for i, value in enumerate(self.board):
                x, y = 140 + i % 4 * 90, 20 + i // 4 * 90
                draw.rectangle((x, y, x + 85, y + 85), "#dee6f0")
                if value:
                    draw.text((x + 26, y + 26), str(value), fill="black", font=FONT)
        elif task == "scroll":
            for i in range(8):
                draw.text((40, 15 + i * 48), f"Row {self.top+i}", fill="black", font=FONT)
        else:
            draw.rectangle((400, 72, 560, 128), "#ffe8a6")
            draw.text((426, 84), "Details", fill="black", font=FONT)
            draw.text((30, 210), self.output, fill="black", font=FONT)
            x, y = self.cursor
            draw.ellipse((x-6, y-6, x+6, y+6), fill="black")
        return image

    def apply(self, action):
        if action["op"] == "move":
            pointer = VirtualPointer()
            pointer.pointer_path([(action["x"], action["y"])], False)
            self.cursor = pointer.position
            assert self.cursor == (480, 100)
            return
        self.target.deliver(action, "Background")
        msg = w.MSG()
        while user.PeekMessageW(c.byref(msg), w.HWND(self.target.handle), 0x100, 0x20A, 1):
            if msg.message == 0x100:
                key = next(k for k in ARROWS if VIRTUAL_KEYS[k] == msg.wParam)
                moved = list(slide(self.board, key))
                assert tuple(moved) != self.board and sum(moved) == sum(self.board)
                moved[moved.index(0)] = 2
                self.board = tuple(moved)
            elif msg.message == 0x202:
                x, y = msg.lParam & 65535, (msg.lParam >> 16) & 65535
                assert 400 <= x <= 560 and 72 <= y <= 128
                self.output = "Details opened"
            elif msg.message == 0x20A:
                self.top -= c.c_short(msg.wParam >> 16).value // 120
            elif msg.message == 0x102:
                self.output += chr(msg.wParam)


CASES = {
    "move": ("Move the pointer onto Details", dict(op="move", x=750, y=250)),
    "click": ("Open the details panel", dict(op="click", x=750, y=250)),
    "scroll": ("Show the next three rows", dict(op="scroll", x=500, y=500, dy=360)),
    "type": ("Fill in the title", dict(op="type", text="Halodive benchmark")),
    "tiles": ("Move the tiles one step", None),
}


def run_case(server, handle, task, steps):
    fixture = Fixture(handle)
    prompt, proposal = CASES[task]
    timings = []
    mode = "Drive" if task == "move" else "Background"
    req = dict(provider="OpenAI", key="fixture", model="fixture", mode=mode,
               text=prompt, _api_timing=timings.append)
    before = fixture.render(task)
    start = time.perf_counter_ns()
    for index in range(steps):
        if task == "tiles":
            key = next(k for k in ARROWS[index % 4:] + ARROWS[:index % 4]
                       if slide(fixture.board, k) != fixture.board)
            proposal = dict(op="press", keys=key)
        server.proposal = proposal
        frame = io.BytesIO()
        before.save(frame, "JPEG", quality=90)
        reply = planner.next_step(req, base64.b64encode(frame.getvalue()).decode("ascii"), [])
        assert reply == proposal
        fixture.apply(check(reply, SIZE, mode, model=True))
        after = fixture.render(task)
        end = time.perf_counter_ns()
        assert before.tobytes() != after.tobytes()
        before = after
    if task == "type":
        assert fixture.output == proposal["text"]
    if task == "scroll":
        assert fixture.top == 4
    if task == "click":
        assert fixture.output == "Details opened"
    if task == "tiles":
        assert sum(fixture.board) == sum(START) + steps * 2
    assert len(timings) == steps
    return sum(timings), (end - start) / 1e6


def benchmark(runs, delay):
    user.CreateWindowExW.restype = w.HWND
    handle = user.CreateWindowExW(0x08000080, "EDIT", "", 0x90000000,
                                  -20000, -20000, *SIZE, 0, 0, 0, 0)
    if not handle:
        raise c.WinError()
    rows = []
    try:
        with simulated_api(delay) as server:
            run_case(server, handle, "move", 1)  # Warm the HTTP and JPEG libraries.
            for task, steps in [(name, 1) for name in CASES] + [("tiles", 10)]:
                samples = []
                for trial in range(1, runs + 1):
                    http, elapsed = run_case(server, handle, task, steps)
                    rows.append((task, steps, trial, delay, round(http, 3), round(elapsed, 3)))
                    samples.append(elapsed)
                print(f"{task} x{steps}: {mean(samples):.1f} ms average", flush=True)
    finally:
        user.DestroyWindow(w.HWND(handle))
    return rows


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runs", type=int, default=3, choices=range(1, 21))
    parser.add_argument("--delay-ms", type=float, default=AVERAGE_DELAY_MS)
    parser.add_argument("--csv")
    args = parser.parse_args()
    if not 0 <= args.delay_ms <= 60000 or not __debug__:
        parser.error("Use normal Python with a simulated delay between 0 and 60000 ms.")
    rows = benchmark(args.runs, args.delay_ms)
    if args.csv:
        with open(args.csv, "x", encoding="utf-8", newline="") as file:
            writer = csv.writer(file, lineterminator="\n")
            writer.writerow(("task", "steps", "trial", "delay_ms", "http_ms", "effect_ms"))
            writer.writerows(rows)
