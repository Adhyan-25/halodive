"""Bind input to one Windows client area. No global input in Background mode."""

import ctypes as c
import math
import time
from ctypes import wintypes as w

from grammar import read_chord
from packets import VIRTUAL_KEYS, DrivePackets

user = c.WinDLL("user32", use_last_error=True)
user.SetProcessDpiAwarenessContext(c.c_void_p(-4))
for name in (
    "GetForegroundWindow",
    "WindowFromPoint",
    "GetAncestor",
    "ChildWindowFromPointEx",
):
    getattr(user, name).restype = w.HWND
user.WindowFromPoint.argtypes = [w.POINT]
user.ChildWindowFromPointEx.argtypes = [w.HWND, w.POINT, w.UINT]
user.GetWindowThreadProcessId.argtypes = [w.HWND, c.POINTER(w.DWORD)]
user.PostMessageW.argtypes = [w.HWND, w.UINT, w.WPARAM, w.LPARAM]
user.GetAncestor.argtypes = [w.HWND, w.UINT]
user.FindWindowExW.argtypes = [w.HWND, w.HWND, w.LPCWSTR, w.LPCWSTR]
user.FindWindowExW.restype = w.HWND
user.GetAsyncKeyState.restype = c.c_short
for name in ("IsWindowVisible", "IsIconic", "IsWindowEnabled"):
    getattr(user, name).argtypes = [w.HWND]
for name in ("ClientToScreen", "ScreenToClient"):
    getattr(user, name).argtypes = [w.HWND, c.POINTER(w.POINT)]
user.GetClientRect.argtypes = [w.HWND, c.POINTER(w.RECT)]


class ThreadWindows(c.Structure):
    _fields_ = [
        ("size", w.DWORD),
        ("flags", w.DWORD),
        ("active", w.HWND),
        ("focus", w.HWND),
        ("capture", w.HWND),
        ("menu", w.HWND),
        ("move", w.HWND),
        ("caret", w.HWND),
        ("rect", w.RECT),
    ]


class Window:
    def __init__(self, req):
        self.handle = req.get("hwnd", 0)
        self.pid = req.get("pid", 0)
        self.core = None
        self.origin = (0, 0)
        self.size = (1280, 720)
        if self.handle:
            self.origin, self.size = self.geometry()
            if req.get("app", "").lower() == "applicationframehost":
                self.core = self.hosted_child()

    def hosted_child(self):
        # Windows hosts some packaged apps in a frame owned by another PID.
        # Pin the one direct CoreWindow to this task, never an arbitrary child.
        cls = "Windows.UI.Core.CoreWindow"
        hwnd = user.FindWindowExW(self.handle, None, cls, None)
        if not hwnd or user.FindWindowExW(self.handle, hwnd, cls, None):
            return None
        pid = w.DWORD()
        if user.GetWindowThreadProcessId(hwnd, c.byref(pid)) and user.IsWindowVisible(hwnd):
            return hwnd, pid.value
        return None

    def check(self, handle):
        pid = w.DWORD()
        thread = user.GetWindowThreadProcessId(handle, c.byref(pid))
        if (
            not thread
            or (pid.value != self.pid and not (
                handle != self.handle and self.core == (handle, pid.value)
                and self.hosted_child() == self.core
            ))
            or user.GetAncestor(handle, 2) != self.handle
        ):
            raise ValueError("The selected window closed or the target changed.")
        return thread

    def geometry(self):
        self.check(self.handle)
        rect, point = w.RECT(), w.POINT()
        if (
            not user.IsWindowVisible(self.handle)
            or user.IsIconic(self.handle)
            or not user.IsWindowEnabled(self.handle)
            or not user.GetClientRect(self.handle, c.byref(rect))
            or not user.ClientToScreen(self.handle, c.byref(point))
            or not min(rect.right, rect.bottom) > 0
        ):
            raise ValueError("Restore the selected window and try again.")
        return (point.x, point.y), (rect.right, rect.bottom)

    def verify(self):
        if self.core and self.hosted_child() != self.core:
            raise ValueError("The packaged app changed. Select its window again.")
        if self.geometry() != (self.origin, self.size):
            raise ValueError("The window moved or resized. Run again.")

    def pointer(self, pt):
        x, y = (pt[i] - self.origin[i] for i in (0, 1))
        if 0 <= x < self.size[0] and 0 <= y < self.size[1]:
            return x, y
        return None

    def recipient(self, point):
        h = self.handle
        while True:
            self.check(h)
            local = w.POINT(*point)
            if not user.ScreenToClient(h, c.byref(local)):
                raise ValueError("Point unavailable.")
            child = user.ChildWindowFromPointEx(h, local, 7)
            if not child or child == h:
                return h, (local.x, local.y)
            h = child

    def keyboard_target(self, typing=False):
        info = ThreadWindows()
        info.size = c.sizeof(info)
        if not user.GetGUIThreadInfo(self.check(self.handle), c.byref(info)):
            raise ValueError("Cannot identify the active field.")
        child = info.focus or info.caret or info.active or self.handle
        # A confirmation dialog can leave a background thread with no focused
        # control. Avoid sending the text to the frame where it is discarded.
        if typing and child == self.handle:
            edits = []
            callback = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)

            @callback
            def collect(h, _):
                name = c.create_unicode_buffer(128)
                user.GetClassNameW(w.HWND(h), name, len(name))
                control = name.value.lower()
                if (
                    (
                        control == "edit"
                        or control.startswith(("richedit", "windowsforms10.edit."))
                    )
                    and user.IsWindowVisible(h)
                    and user.IsWindowEnabled(h)
                ):
                    edits.append(h)
                return True

            user.EnumChildWindows(w.HWND(self.handle), collect, 0)
            if len(edits) > 1:
                raise ValueError(
                    "Multiple text fields. Use Drive and focus the intended field."
                )
            if edits:
                child = edits[0]
        self.check(child)
        if typing and user.GetWindowLongW(w.HWND(child), -16) & 0x20:
            name = c.create_unicode_buffer(128)
            user.GetClassNameW(w.HWND(child), name, len(name))
            if "edit" in name.value.lower():
                raise ValueError("Password fields are excluded.")
        return child

    def deliver(self, action, mode):
        self.verify()
        op = action["op"]
        drive = mode == "Drive"
        if drive:
            if user.GetForegroundWindow() != self.handle:
                raise ValueError("Focus changed. No input sent.")
            if any(
                user.GetAsyncKeyState(k) & 0x8000 for k in (1, 2, 16, 17, 18, 91, 92)
            ):
                raise ValueError("Release held buttons and modifiers.")
        if op in ("drag", "move"):
            if not drive:
                raise ValueError("Pointer input requires Drive.")
            x, y = action["x"], action["y"]
            dx = action.get("x2", x) - x
            dy = action.get("y2", y) - y
            count = 32 if op == "drag" else 1
            path = []
            for i in range(count + 1):
                point = (
                    self.origin[0] + x + round(dx * i / count),
                    self.origin[1] + y + round(dy * i / count),
                )
                self.check(user.WindowFromPoint(w.POINT(*point)))
                path.append(point)
            DrivePackets().pointer_path(path, op == "drag")
            return
        if op in ("click", "scroll"):
            point = (self.origin[0] + action["x"], self.origin[1] + action["y"])
            wheel = (
                -int(
                    math.copysign(max(1, round(abs(action["dy"]) / 120)), action["dy"])
                )
                if op == "scroll"
                else 0
            )
            button, count = action.get("button", "left"), action.get("count", 1)
            if drive:
                self.check(user.WindowFromPoint(w.POINT(*point)))
                DrivePackets().mouse_packet(*point, button, count, wheel)
                return
            h, local = self.recipient(point)

            def packed(p):
                return (p[0] & 65535) | ((p[1] & 65535) << 16)

            if wheel:
                self.post(h, 0x20A, (wheel * 120 & 65535) << 16, packed(point))
            else:
                down, mask = (0x204, 2) if button == "right" else (0x201, 1)
                for _ in range(count):
                    self.post(h, down, mask, packed(local))
                    self.post(h, down + 1, 0, packed(local))
            return
        h = self.keyboard_target(typing=op == "type")
        if op == "press":
            keys = read_chord(action["keys"])
            if drive:
                DrivePackets().chord_packet(keys)
            else:
                vk = VIRTUAL_KEYS[keys[0]]
                self.post(h, 0x100, vk, 1)
                self.post(h, 0x101, vk, 0xC0000001)
        elif op == "type":
            if drive:
                DrivePackets().text_packet(action["text"])
            else:
                raw = action["text"].encode("utf-16-le")
                for i in range(0, len(raw), 2):
                    self.post(h, 0x102, raw[i] | (raw[i + 1] << 8), 1)
                    if i % 32 == 30:
                        time.sleep(0.01)

    def post(self, h, msg, wp, lp):
        self.check(h)
        if not user.PostMessageW(h, msg, wp, lp):
            raise ValueError("Windows refused the background action.")
