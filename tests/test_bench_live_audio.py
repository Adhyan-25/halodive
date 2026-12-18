"""Generated WAV and mocked SAPI tests; these never invoke speech hardware."""

from __future__ import annotations

import array
import json
import math
import subprocess
import wave

from halodive import bench_live


def _write_test_wav(path, *, rate: int = 24_000) -> None:
    samples = array.array("h", (int(6000 * math.sin(2 * math.pi * 440 * i / rate)) for i in range(rate // 2)))
    with wave.open(str(path), "wb") as wav:
        wav.setnchannels(1)
        wav.setsampwidth(2)
        wav.setframerate(rate)
        wav.writeframes(samples.tobytes())


def test_sapi_ssml_escapes_text_and_translates_pause_marker() -> None:
    ssml = bench_live._sapi_ssml('Say <hello & goodbye>. [[slnc 800]] Next.')

    assert "Say &lt;hello &amp; goodbye&gt;." in ssml
    assert '<silence msec="800"/>' in ssml
    assert "[[slnc" not in ssml
    assert ssml.startswith('<speak version="1.0"')


def test_windows_make_wav_uses_mocked_sapi_and_returns_pcm16_mono(tmp_path, monkeypatch) -> None:
    calls = []
    monkeypatch.setattr(bench_live.sys, "platform", "win32")
    monkeypatch.setattr(bench_live.shutil, "which", lambda name: "C:/Windows/System32/WindowsPowerShell/v1.0/powershell.exe")

    def fake_run(args, **kwargs):
        calls.append((args, kwargs))
        payload = json.loads(kwargs["env"]["HALODIVE_BENCH_AUDIO_JSON"])
        _write_test_wav(payload["path"])
        return subprocess.CompletedProcess(args, 0, stdout="", stderr="")

    monkeypatch.setattr(bench_live.subprocess, "run", fake_run)
    out = tmp_path / "generated" / "request.wav"
    result = bench_live.make_wav(bench_live.REQUEST, out)

    assert result == out
    assert len(calls) == 1
    assert calls[0][0][0].endswith("powershell.exe")
    assert "SpeakSsml" in calls[0][0][-1]
    pcm, rate = bench_live.read_wav(out)
    assert rate == bench_live.WIRE_RATE
    assert len(pcm) > 0 and len(pcm) % 2 == 0
    assert bench_live.voiced_span(pcm, rate)[1] > 0


def test_windows_make_wav_reports_missing_powershell(tmp_path, monkeypatch) -> None:
    monkeypatch.setattr(bench_live.sys, "platform", "win32")
    monkeypatch.setattr(bench_live.shutil, "which", lambda _name: None)

    try:
        bench_live.make_wav("test", tmp_path / "request.wav")
    except RuntimeError as exc:
        assert "Windows PowerShell" in str(exc)
    else:
        raise AssertionError("missing SAPI host should be reported")
