"""Offline coverage for the private whisper.cpp JSONL helper."""
from __future__ import annotations

import base64
import ctypes
import gc
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest
import wave


ROOT = Path(__file__).resolve().parents[1]
HELPER = ROOT / "engine" / "warm_voice.py"
SPEC = importlib.util.spec_from_file_location("warm_voice", HELPER)
voice = importlib.util.module_from_spec(SPEC)
assert SPEC.loader is not None
SPEC.loader.exec_module(voice)


def wav_bytes(rate: int = 16000) -> bytes:
    samples = struct.pack("<8h", 0, 512, 1024, 512, 0, -512, -1024, -512)
    output = io.BytesIO()
    with wave.open(output, "wb") as target:
        target.setnchannels(1)
        target.setsampwidth(2)
        target.setframerate(rate)
        target.writeframes(samples)
    return output.getvalue()


class WarmVoiceTests(unittest.TestCase):
    def test_whisper_buffer_matches_signed_pcm_reference(self) -> None:
        # One mono fixture covers every possible PCM16 sample. Stereo includes
        # both overflowing 16-bit sums, odd sums, and an unpaired-sign mix.
        fixtures = [
            (1, range(-32768, 32768)),
            (2, [-32768, -32768, 32767, 32767, -32768, 32767, 17, 0, -17, 0]),
        ]
        for channels, values in fixtures:
            with self.subTest(channels=channels):
                output = io.BytesIO()
                with wave.open(output, "wb") as target:
                    target.setparams((channels, 2, 16000, 0, "NONE", "not compressed"))
                    # wave.writeframes expects PCM in native byte order.
                    target.writeframes(struct.pack(f"={len(values)}h", *values))
                encoded = base64.b64encode(output.getvalue()).decode("ascii")
                samples, count = voice._samples_from_wav(encoded)
                self.assertEqual(count, len(values) // channels)
                self.assertEqual(samples._type_, ctypes.c_float)
                expected = [
                    sum(values[i:i + channels]) / (32768 * channels)
                    for i in range(0, len(values), channels)
                ]
                gc.collect()  # ctypes must keep the float storage alive on return.
                self.assertEqual(bytes(samples), struct.pack(f"={count}f", *expected))

    def test_rejects_truncated_pcm_before_conversion(self) -> None:
        encoded = base64.b64encode(wav_bytes()[:-1]).decode("ascii")
        with self.assertRaisesRegex(ValueError, "truncated"):
            voice._samples_from_wav(encoded)

    def test_reads_mono_and_stereo_pcm(self) -> None:
        mono = base64.b64encode(wav_bytes()).decode("ascii")
        array, count = voice._samples_from_wav(mono)
        self.assertEqual(count, 8)
        self.assertAlmostEqual(array[1], 512 / 32768)

        output = io.BytesIO()
        with wave.open(output, "wb") as target:
            target.setnchannels(2)
            target.setsampwidth(2)
            target.setframerate(16000)
            target.writeframes(struct.pack("<4h", 1000, -1000, 1200, 800))
        stereo, count = voice._samples_from_wav(base64.b64encode(output.getvalue()).decode("ascii"))
        self.assertEqual(count, 2)
        self.assertAlmostEqual(stereo[0], 0.0)
        self.assertAlmostEqual(stereo[1], 2000 / 65536)

    def test_rejects_bad_rate_and_invalid_base64(self) -> None:
        with self.assertRaisesRegex(ValueError, "sample rate"):
            voice._samples_from_wav(base64.b64encode(wav_bytes(44100)).decode("ascii"))
        with self.assertRaisesRegex(ValueError, "base64"):
            voice._samples_from_wav("%%%not-base64%%")

    @unittest.skipUnless(os.name == "nt", "the installed whisper DLL is Windows-only")
    def test_reuses_loaded_model_for_generated_speech(self) -> None:
        folder = Path(os.environ.get("LOCALAPPDATA", "")) / "Halodive" / "voice"
        if not (folder / "whisper.dll").is_file() or not (folder / "base.en.bin").is_file():
            self.skipTest("the user's local whisper.cpp English model is not installed")
        powershell = shutil.which("powershell.exe")
        if not powershell:
            self.skipTest("Windows PowerShell is unavailable for offline speech generation")

        with tempfile.TemporaryDirectory(prefix="halodive-warm-voice-") as temp:
            wav_path = Path(temp) / "generated.wav"
            quoted_path = str(wav_path).replace("'", "''")
            script = (
                "Add-Type -AssemblyName System.Speech; "
                "$s = New-Object System.Speech.Synthesis.SpeechSynthesizer; "
                "$f = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, "
                "[System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, "
                "[System.Speech.AudioFormat.AudioChannel]::Mono); "
                f"$s.SetOutputToWaveFile('{quoted_path}', $f); "
                "$s.Speak('The quick brown fox jumps over the lazy dog.'); "
                "$s.Dispose()"
            )
            generated = subprocess.run(
                [powershell, "-NoProfile", "-NonInteractive", "-Command", script],
                capture_output=True,
                text=True,
                timeout=30,
            )
            self.assertEqual(generated.returncode, 0, generated.stderr[-1000:])
            audio = base64.b64encode(wav_path.read_bytes()).decode("ascii")
            protocol = "\n".join(
                [
                    json.dumps({"language": "en"}),
                    json.dumps({"wave": audio, "preview": True}),
                    json.dumps({"wave": audio, "preview": False}),
                    "",
                ]
            )
            run = subprocess.run(
                [sys.executable, str(HELPER)],
                input=protocol,
                capture_output=True,
                text=True,
                timeout=120,
            )
            self.assertEqual(run.returncode, 0, run.stderr[-1500:])
            lines = [json.loads(line) for line in run.stdout.splitlines()]
            self.assertEqual(lines[0], {"ready": True})
            self.assertEqual(len(lines), 3)
            for reply in lines[1:]:
                self.assertIn("text", reply, (reply, run.stderr[-1500:]))
                text = reply["text"].lower()
                self.assertIn("quick brown fox", text)
                self.assertIn("lazy dog", text)


if __name__ == "__main__":
    unittest.main()
