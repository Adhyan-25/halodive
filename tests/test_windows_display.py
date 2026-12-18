"""Windows display/capture/doctor selection. Skipped on other platforms."""

from __future__ import annotations

import sys

import pytest

pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="Windows-only")


def test_display_number_from_device_name():
    from halodive.capture.displays_win import _display_number

    assert _display_number(r"\\.\DISPLAY1", 9) == 1
    assert _display_number(r"\\.\DISPLAY12", 9) == 12
    assert _display_number("", 4) == 4


def test_windows_displays_and_cursor_are_physical_pixels():
    from halodive.capture.displays import list_displays, pick_display

    displays = list_displays()
    assert displays, "expected at least one Windows display"
    assert displays[0].is_main
    assert all(d.width_pt > 0 and d.height_pt > 0 and d.scale == 1.0 for d in displays)
    picked = pick_display(0)
    assert picked in displays


def test_windows_capture_backend_selection():
    from halodive.capture import backends

    assert isinstance(backends.make_backend("auto"), backends.MSSBackend)
    assert isinstance(backends.make_backend("mss"), backends.MSSBackend)
    with pytest.raises(backends.CaptureError, match="macOS-only"):
        backends.make_backend("sck")


def test_win32_mask_enumeration_accepts_native_callback_signature(monkeypatch):
    # EnumWindows passes HWND and LPARAM. ctypes logs and swallows errors in
    # callbacks, which could otherwise leave exclusions silently ineffective.
    import sys
    from halodive.capture.windows_mask import visible_window_rectangles
    errors = []
    monkeypatch.setattr(sys, "unraisablehook", errors.append)
    assert visible_window_rectangles(["halodive-missing-fixture.exe"]) == []
    assert not errors


def test_windows_doctor_permission_rows_need_no_macos_fixes():
    from halodive.cli import _perm_checks_windows

    rows = _perm_checks_windows()
    names = [name for name, _status, _why in rows]
    assert names == ["Screen capture", "Input injection", "Microphone"]
    assert all(status not in {"MISSING", "DENIED"} for _name, status, _why in rows)
