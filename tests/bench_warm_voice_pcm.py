"""Offline warm-voice input preparation benchmark (no Whisper, mic or network).

Run: python tests/bench_warm_voice_pcm.py
Compare a trusted previous helper with --baseline path/to/old_warm_voice.py.
Each call decodes the same deterministic base64 WAV and returns its native
float buffer. Peak traced allocations exclude fixture construction; latency
is the median of nine warm batches, with allocation tracing turned off.
"""
import argparse
import base64
import importlib.util
import io
import statistics
import struct
import timeit
import tracemalloc
import wave
from pathlib import Path


def load(path):
    spec = importlib.util.spec_from_file_location("warm_voice_bench", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module._samples_from_wav


def fixture(channels, seconds):
    block = struct.pack("=8h", -32768, -20000, -2000, -100, 0, 1000, 20000, 32767)
    out = io.BytesIO()
    with wave.open(out, "wb") as writer:
        writer.setparams((channels, 2, 16000, 0, "NONE", "not compressed"))
        writer.writeframes(block * (seconds * 16000 * channels // 8))
    return base64.b64encode(out.getvalue()).decode("ascii")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path)
    args = parser.parse_args()
    current = load(Path(__file__).resolve().parents[1] / "engine" / "warm_voice.py")
    refs = ([("baseline", load(args.baseline))] if args.baseline else []) + [("current", current)]
    print("channels,seconds,version,median_ms,peak_MiB")
    for channels, seconds in [(1, 2), (1, 10), (2, 10), (1, 30)]:
        data = fixture(channels, seconds)
        reference, count = current(data)
        for tag, convert in refs:
            samples, n = convert(data)
            if n != count or bytes(samples) != bytes(reference):
                raise ValueError("Different samples: timing comparison invalid")
            runs = timeit.repeat(lambda: convert(data), repeat=9, number=3)
            tracemalloc.start()
            convert(data)
            _, peak = tracemalloc.get_traced_memory()
            tracemalloc.stop()
            print(f"{channels},{seconds},{tag},{statistics.median(runs)*1000/3:.2f},{peak/2**20:.2f}", flush=True)
