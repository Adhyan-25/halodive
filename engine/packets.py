"""Windows input packets and physical screen geometry for Halodive."""

from __future__ import annotations

import ctypes
from ctypes import wintypes

EVENT_MARK = 0x48414C4F

INPUT_MOUSE = 0
INPUT_KEYBOARD = 1

MOUSEEVENTF_MOVE = 0x0001
MOUSEEVENTF_LEFTDOWN = 0x0002
MOUSEEVENTF_LEFTUP = 0x0004
MOUSEEVENTF_RIGHTDOWN = 0x0008
MOUSEEVENTF_RIGHTUP = 0x0010
MOUSEEVENTF_MIDDLEDOWN = 0x0020
MOUSEEVENTF_MIDDLEUP = 0x0040
MOUSEEVENTF_WHEEL = 0x0800
MOUSEEVENTF_HWHEEL = 0x1000
MOUSEEVENTF_ABSOLUTE = 0x8000
MOUSEEVENTF_VIRTUALDESK = 0x4000

KEYEVENTF_EXTENDEDKEY = 0x0001
KEYEVENTF_KEYUP = 0x0002
KEYEVENTF_UNICODE = 0x0004

WHEEL_DELTA = 120

SM_XVIRTUALSCREEN = 76
SM_YVIRTUALSCREEN = 77
SM_CXVIRTUALSCREEN = 78
SM_CYVIRTUALSCREEN = 79

ULONG_PTR = ctypes.c_size_t


class MOUSEINPUT(ctypes.Structure):
    _fields_ = [
        ("dx", wintypes.LONG),
        ("dy", wintypes.LONG),
        ("mouseData", wintypes.DWORD),
        ("dwFlags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ULONG_PTR),
    ]


class KEYBDINPUT(ctypes.Structure):
    _fields_ = [
        ("wVk", wintypes.WORD),
        ("wScan", wintypes.WORD),
        ("dwFlags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ULONG_PTR),
    ]


class HARDWAREINPUT(ctypes.Structure):
    _fields_ = [
        ("uMsg", wintypes.DWORD),
        ("wParamL", wintypes.WORD),
        ("wParamH", wintypes.WORD),
    ]


class _INPUTUNION(ctypes.Union):
    _fields_ = [("mi", MOUSEINPUT), ("ki", KEYBDINPUT), ("hi", HARDWAREINPUT)]


class INPUT(ctypes.Structure):
    _anonymous_ = ("u",)
    _fields_ = [("type", wintypes.DWORD), ("u", _INPUTUNION)]


def pointer_record(flags: int, dx: int = 0, dy: int = 0, data: int = 0) -> INPUT:
    inp = INPUT()
    inp.type = INPUT_MOUSE
    inp.mi = MOUSEINPUT(dx, dy, data & 0xFFFFFFFF, flags, 0, EVENT_MARK)
    return inp


def key_record(vk: int = 0, scan: int = 0, flags: int = 0) -> INPUT:
    inp = INPUT()
    inp.type = INPUT_KEYBOARD
    inp.ki = KEYBDINPUT(vk, scan, flags, 0, EVENT_MARK)
    return inp


def desktop_units(
    x: float, y: float, left: int, top: int, width: int, height: int
) -> tuple[int, int]:
    """Virtual-screen pixel -> SendInput ABSOLUTE 0..65535 coordinates."""

    def axis(value: float, origin: int, span: int) -> int:
        if span <= 1:
            return 0
        scaled = round((value - origin) * 65535 / (span - 1))
        return max(0, min(65535, int(scaled)))

    return axis(x, left, width), axis(y, top, height)


VIRTUAL_KEYS: dict[str, int] = {}
for _ch in "abcdefghijklmnopqrstuvwxyz":
    VIRTUAL_KEYS[_ch] = ord(_ch.upper())
for _ch in "0123456789":
    VIRTUAL_KEYS[_ch] = ord(_ch)
VIRTUAL_KEYS.update(
    {
        "=": 0xBB,
        "+": 0xBB,
        "-": 0xBD,
        "[": 0xDB,
        "]": 0xDD,
        "'": 0xDE,
        ";": 0xBA,
        "\\": 0xDC,
        ",": 0xBC,
        "/": 0xBF,
        ".": 0xBE,
        "`": 0xC0,
        "enter": 0x0D,
        "tab": 0x09,
        "space": 0x20,
        "backspace": 0x08,
        "escape": 0x1B,
        "delete": 0x2E,
        "home": 0x24,
        "end": 0x23,
        "pageup": 0x21,
        "pagedown": 0x22,
        "left": 0x25,
        "up": 0x26,
        "right": 0x27,
        "down": 0x28,
        "help": 0x2F,
        "capslock": 0x14,
        "f1": 0x70,
        "f2": 0x71,
        "f3": 0x72,
        "f4": 0x73,
        "f5": 0x74,
        "f6": 0x75,
        "f7": 0x76,
        "f8": 0x77,
        "f9": 0x78,
        "f10": 0x79,
        "f11": 0x7A,
        "f12": 0x7B,
        "volumeup": 0xAF,
        "volumedown": 0xAE,
        "mute": 0xAD,
        "shift": 0xA0,
        "alt": 0xA4,
        "control": 0xA2,
    }
)

EXTENDED_VKS = frozenset(
    {
        0x2D,
        0x2E,
        0x24,
        0x23,
        0x21,
        0x22,
        0x25,
        0x26,
        0x27,
        0x28,
        0x90,
        0x2C,
        0x91,
        0x5B,
        0x5C,
        0xA3,
        0xA5,
    }
)

BUTTON_DOWN = {
    "left": MOUSEEVENTF_LEFTDOWN,
    "right": MOUSEEVENTF_RIGHTDOWN,
    "middle": MOUSEEVENTF_MIDDLEDOWN,
}
BUTTON_UP = {
    "left": MOUSEEVENTF_LEFTUP,
    "right": MOUSEEVENTF_RIGHTUP,
    "middle": MOUSEEVENTF_MIDDLEUP,
}


class DrivePackets:
    name = "sendinput"

    def __init__(self) -> None:
        self._user32 = ctypes.WinDLL("user32", use_last_error=True)
        self._user32.SendInput.argtypes = [
            wintypes.UINT,
            ctypes.POINTER(INPUT),
            ctypes.c_int,
        ]
        self._user32.SendInput.restype = wintypes.UINT

    def _inject_batch(self, inputs: list[INPUT]) -> None:
        if not inputs:
            return
        array = (INPUT * len(inputs))(*inputs)
        sent = self._user32.SendInput(len(inputs), array, ctypes.sizeof(INPUT))
        if sent != len(inputs):
            err = ctypes.get_last_error()
            raise OSError(
                err or 1,
                f"SendInput failed ({sent}/{len(inputs)} events); the target window may be elevated (UIPI)",
            )

    def _desktop_bounds(self) -> tuple[int, int, int, int]:
        metrics = self._user32.GetSystemMetrics
        return (
            metrics(SM_XVIRTUALSCREEN),
            metrics(SM_YVIRTUALSCREEN),
            metrics(SM_CXVIRTUALSCREEN),
            metrics(SM_CYVIRTUALSCREEN),
        )

    def _move_records(self, x: float, y: float) -> list[INPUT]:
        left, top, width, height = self._desktop_bounds()
        nx, ny = desktop_units(x, y, left, top, width, height)
        return [
            pointer_record(
                MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
                nx,
                ny,
            )
        ]

    def _key_records(self, vk: int, up: bool) -> list[INPUT]:
        scan = int(self._user32.MapVirtualKeyW(vk, 0)) & 0xFF  # MAPVK_VK_TO_VSC
        flags = KEYEVENTF_KEYUP if up else 0
        if vk in EXTENDED_VKS:
            flags |= KEYEVENTF_EXTENDEDKEY
        return [key_record(vk=vk, scan=scan, flags=flags)]

    def mouse_packet(self, x, y, button, count, wheel):
        packets = self._move_records(x, y)
        if wheel:
            packets.append(pointer_record(MOUSEEVENTF_WHEEL, data=wheel * WHEEL_DELTA))
        else:
            for _ in range(count):
                packets.extend(
                    [
                        pointer_record(BUTTON_DOWN[button]),
                        pointer_record(BUTTON_UP[button]),
                    ]
                )
        self._inject_batch(packets)

    def pointer_path(self, path, drag):
        # Submit one batch so cancellation between waypoints cannot strand a held button.
        records = self._move_records(*path[0])
        if drag:
            records.append(pointer_record(MOUSEEVENTF_LEFTDOWN))
            for point in path[1:]:
                records.extend(self._move_records(*point))
            records.append(pointer_record(MOUSEEVENTF_LEFTUP))
        try:
            self._inject_batch(records)
        except OSError:
            if drag:
                self._inject_batch([pointer_record(MOUSEEVENTF_LEFTUP)])
            raise

    def chord_packet(self, keys):
        codes = [VIRTUAL_KEYS[k] for k in keys]
        self._inject_batch(
            [self._key_records(v, False)[0] for v in codes]
            + [self._key_records(v, True)[0] for v in reversed(codes)]
        )

    def text_packet(self, text):
        packets = []
        units = text.encode("utf-16-le")
        for i in range(0, len(units), 2):
            code_unit = units[i] | (units[i + 1] << 8)
            packets.append(key_record(scan=code_unit, flags=KEYEVENTF_UNICODE))
            packets.append(
                key_record(scan=code_unit, flags=KEYEVENTF_UNICODE | KEYEVENTF_KEYUP)
            )
        self._inject_batch(packets)
