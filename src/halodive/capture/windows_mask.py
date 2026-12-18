"""Conservative, pre/post masking for excluded Windows applications."""

from __future__ import annotations

import ctypes
import math
import ntpath
from ctypes import wintypes
from typing import Callable, Iterable

from PIL import Image, ImageDraw

from ..types import DisplayGeometry

Rect = tuple[int, int, int, int]


class WindowMaskError(RuntimeError):
    pass


def normalize_executable_names(names: Iterable[str] | None) -> frozenset[str]:
    """Normalize exact Windows executable basenames; reject ambiguous input."""
    normalized: set[str] = set()
    for raw in names or ():
        if not isinstance(raw, str):
            raise WindowMaskError("--exclude-app must contain executable names.")
        value = raw.strip().replace("/", "\\")
        name = ntpath.basename(value)
        if not name or name in (".", "..") or any(ch in name for ch in '*?<>|"'):
            raise WindowMaskError("--exclude-app must contain valid executable names.")
        if not name.lower().endswith(".exe"):
            raise WindowMaskError("--exclude-app values on Windows must end in .exe.")
        normalized.add(name.casefold())
    return frozenset(normalized)


def visible_window_rectangles(executable_names: Iterable[str]) -> list[Rect]:
    """Return visible top-level rectangles owned by the exact named executables.

    Any Win32 inspection error aborts the scan. Returning an incomplete list
    could leave an excluded application's pixels unmasked.
    """
    names = normalize_executable_names(executable_names)
    if not names:
        return []
    if not hasattr(ctypes, "WinDLL"):
        raise WindowMaskError("Windows window inspection is unavailable.")

    user32 = ctypes.WinDLL("user32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    enum_proc = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    user32.EnumWindows.argtypes = [enum_proc, wintypes.LPARAM]
    user32.EnumWindows.restype = wintypes.BOOL
    user32.IsWindowVisible.argtypes = [wintypes.HWND]
    user32.IsWindowVisible.restype = wintypes.BOOL
    user32.IsIconic.argtypes = [wintypes.HWND]
    user32.IsIconic.restype = wintypes.BOOL
    user32.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user32.GetWindowThreadProcessId.restype = wintypes.DWORD
    user32.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
    user32.GetWindowRect.restype = wintypes.BOOL
    kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    kernel32.OpenProcess.restype = wintypes.HANDLE
    kernel32.QueryFullProcessImageNameW.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]
    kernel32.QueryFullProcessImageNameW.restype = wintypes.BOOL
    kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel32.CloseHandle.restype = wintypes.BOOL

    found: list[Rect] = []
    failures: list[BaseException] = []
    process_names: dict[int, str] = {}

    def process_name(pid: int) -> str:
        handle = kernel32.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not handle:
            raise OSError(ctypes.get_last_error(), "OpenProcess failed while checking excluded windows")
        try:
            capacity = 32768
            path = ctypes.create_unicode_buffer(capacity)
            size = wintypes.DWORD(capacity)
            if not kernel32.QueryFullProcessImageNameW(handle, 0, path, ctypes.byref(size)):
                raise OSError(ctypes.get_last_error(), "QueryFullProcessImageNameW failed")
            return ntpath.basename(path.value).casefold()
        finally:
            if not kernel32.CloseHandle(handle):
                raise OSError(ctypes.get_last_error(), "CloseHandle failed while checking excluded windows")

    def inspect(hwnd, _lparam) -> bool:
        try:
            if not user32.IsWindowVisible(hwnd) or user32.IsIconic(hwnd):
                return True
            pid = wintypes.DWORD()
            if not user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid)) or not pid.value:
                raise OSError(ctypes.get_last_error(), "GetWindowThreadProcessId failed")
            name = process_names.get(pid.value)
            if name is None:
                name = process_name(pid.value)
                process_names[pid.value] = name
            if name not in names:
                return True
            rect = wintypes.RECT()
            if not user32.GetWindowRect(hwnd, ctypes.byref(rect)):
                raise OSError(ctypes.get_last_error(), "GetWindowRect failed")
            if rect.right <= rect.left or rect.bottom <= rect.top:
                raise WindowMaskError("An excluded window had invalid geometry.")
            found.append((rect.left, rect.top, rect.right, rect.bottom))
            return True
        except BaseException as exc:
            failures.append(exc)
            return False

    callback = enum_proc(inspect)
    if not user32.EnumWindows(callback, 0) or failures:
        error = failures[0] if failures else OSError(ctypes.get_last_error(), "EnumWindows failed")
        raise WindowMaskError("Could not safely inspect visible windows for --exclude-app.") from error
    return found


def mask_rectangles(image: Image.Image, display: DisplayGeometry, rectangles: Iterable[Rect]) -> Image.Image:
    """Black out rectangles in virtual-desktop coordinates, clipped to a display."""
    dx, dy = float(display.x), float(display.y)
    dw, dh = float(display.width_pt), float(display.height_pt)
    if not all(math.isfinite(v) for v in (dx, dy, dw, dh)) or dw <= 0 or dh <= 0 or image.width <= 0 or image.height <= 0:
        raise WindowMaskError("Invalid display geometry while masking excluded windows.")

    draw = ImageDraw.Draw(image)
    for raw in rectangles:
        if len(raw) != 4 or not all(math.isfinite(float(v)) for v in raw):
            raise WindowMaskError("Invalid excluded-window rectangle.")
        left, top, right, bottom = map(float, raw)
        if right <= left or bottom <= top:
            raise WindowMaskError("Invalid excluded-window rectangle.")
        left, top = max(left, dx), max(top, dy)
        right, bottom = min(right, dx + dw), min(bottom, dy + dh)
        if right <= left or bottom <= top:
            continue
        x0 = max(0, min(image.width, math.floor((left - dx) * image.width / dw)))
        y0 = max(0, min(image.height, math.floor((top - dy) * image.height / dh)))
        x1 = max(0, min(image.width, math.ceil((right - dx) * image.width / dw)))
        y1 = max(0, min(image.height, math.ceil((bottom - dy) * image.height / dh)))
        if x1 > x0 and y1 > y0:
            draw.rectangle((x0, y0, x1 - 1, y1 - 1), fill=(0, 0, 0))
    return image


def capture_with_exclusions(
    display: DisplayGeometry,
    executable_names: Iterable[str],
    capture: Callable[[], Image.Image],
    enumerate_rectangles: Callable[[Iterable[str]], list[Rect]] | None = None,
) -> Image.Image:
    """Capture between two scans and mask the union of both window positions."""
    names = normalize_executable_names(executable_names)
    if not names:
        return capture()
    enumerate_rectangles = enumerate_rectangles or visible_window_rectangles
    try:
        before = enumerate_rectangles(names)
        image = capture()
        after = enumerate_rectangles(names)
        return mask_rectangles(image, display, list(before) + list(after))
    except WindowMaskError:
        raise
    except Exception as exc:
        raise WindowMaskError("Could not safely mask excluded windows; frame discarded.") from exc
