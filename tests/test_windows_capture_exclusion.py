"""Windows exclusion masking tests use synthetic images and mocked windows."""

from __future__ import annotations

import sys
from types import SimpleNamespace

from PIL import Image
import pytest

from halodive.capture import backends, windows_mask
from halodive.types import DisplayGeometry


def test_executable_names_are_exact_case_insensitive_basenames():
    assert windows_mask.normalize_executable_names([r"C:\Apps\Private.exe", "OTHER.EXE"]) == {
        "private.exe",
        "other.exe",
    }
    with pytest.raises(windows_mask.WindowMaskError, match=r"\.exe"):
        windows_mask.normalize_executable_names(["private"])
    with pytest.raises(windows_mask.WindowMaskError):
        windows_mask.normalize_executable_names(["*.exe"])


def test_mask_clips_to_negative_origin_secondary_display():
    display = DisplayGeometry(2, -100, -50, 100, 100, 1, False)
    image = Image.new("RGB", (100, 100), "red")

    windows_mask.mask_rectangles(image, display, [(-75, -25, -25, 25), (10, 10, 50, 40)])

    assert image.getpixel((30, 30)) == (0, 0, 0)
    assert image.getpixel((75, 50)) == (255, 0, 0)
    assert image.getpixel((74, 74)) == (0, 0, 0)
    assert image.getpixel((75, 75)) == (255, 0, 0)  # right/bottom bounds are clipped


def test_pre_and_post_positions_are_both_masked():
    display = DisplayGeometry(1, 0, 0, 120, 80, 1, True)
    positions = iter([[(10, 10, 30, 30)], [(70, 40, 100, 70)]])
    calls = []

    def enumerate_mock(names):
        calls.append(names)
        return next(positions)

    def capture_mock():
        calls.append("capture")
        return Image.new("RGB", (120, 80), "white")

    image = windows_mask.capture_with_exclusions(display, ["private.exe"], capture_mock, enumerate_mock)

    assert calls == [frozenset({"private.exe"}), "capture", frozenset({"private.exe"})]
    assert image.getpixel((15, 15)) == (0, 0, 0)
    assert image.getpixel((80, 50)) == (0, 0, 0)
    assert image.getpixel((50, 30)) == (255, 255, 255)


def test_pre_scan_error_fails_closed_before_capture():
    captured = []

    def broken_scan(_names):
        raise OSError("mock enumeration failure")

    with pytest.raises(windows_mask.WindowMaskError, match="discarded"):
        windows_mask.capture_with_exclusions(
            DisplayGeometry(1, 0, 0, 10, 10),
            ["private.exe"],
            lambda: captured.append(True) or Image.new("RGB", (10, 10)),
            broken_scan,
        )
    assert captured == []


def test_post_scan_error_discards_captured_image():
    scans = iter([[], OSError("mock post-scan failure")])

    def scan(_names):
        value = next(scans)
        if isinstance(value, Exception):
            raise value
        return value

    with pytest.raises(windows_mask.WindowMaskError, match="discarded"):
        windows_mask.capture_with_exclusions(
            DisplayGeometry(1, 0, 0, 10, 10),
            ["private.exe"],
            lambda: Image.new("RGB", (10, 10), "white"),
            scan,
        )


def test_invalid_display_geometry_fails_closed():
    with pytest.raises(windows_mask.WindowMaskError, match="geometry"):
        windows_mask.mask_rectangles(Image.new("RGB", (10, 10)), DisplayGeometry(1, 0, 0, 0, 10), [(0, 0, 1, 1)])


def test_mss_backend_masks_before_downscaling(monkeypatch):
    class FakeMSS:
        def __enter__(self):
            return self

        def __exit__(self, *_args):
            return False

        def grab(self, region):
            assert region == {"left": -10, "top": 0, "width": 20, "height": 10}
            return SimpleNamespace(size=(20, 10), raw=bytes([0, 0, 255, 0] * 20 * 10))

    positions = iter([[(-8, 2, -2, 8)], []])
    monkeypatch.setitem(sys.modules, "mss", SimpleNamespace(MSS=FakeMSS))
    monkeypatch.setattr(windows_mask, "visible_window_rectangles", lambda _names: next(positions))

    backend = backends.MSSBackend(["private.exe"])
    image = backend.grab(DisplayGeometry(2, -10, 0, 20, 10, 1, False), 1280)

    assert image.getpixel((4, 5)) == (0, 0, 0)
    assert image.getpixel((15, 5)) == (255, 0, 0)
