"""Locate the CLI in the installed Codex MSIX package without trusting PATH."""

from __future__ import annotations

import ctypes
from pathlib import Path

_FAMILY = "OpenAI.Codex_2p2nqsd0c76g0"
_INSUFFICIENT_BUFFER = 122


def installed_codex() -> str | None:
    """Require an OS-registered package and its exact protected install path."""
    try:
        kernel = ctypes.windll.kernel32
        program_files = ctypes.create_unicode_buffer(260)
        # CSIDL_PROGRAM_FILES. Never take the trusted root from an env var.
        if ctypes.windll.shell32.SHGetFolderPathW(None, 0x26, None, 0, program_files):
            return None
        root = Path(program_files.value) / "WindowsApps"
        count, length = ctypes.c_uint32(), ctypes.c_uint32()
        family = kernel.GetPackagesByPackageFamily
        if family(_FAMILY, ctypes.byref(count), None, ctypes.byref(length), None) != _INSUFFICIENT_BUFFER:
            return None
        names = (ctypes.c_wchar_p * count.value)()
        buffer = ctypes.create_unicode_buffer(length.value)
        if family(_FAMILY, ctypes.byref(count), names, ctypes.byref(length), buffer):
            return None
        for name in names[:count.value]:
            path = ctypes.create_unicode_buffer(32768)
            size = ctypes.c_uint32(len(path))
            if kernel.GetPackagePathByFullName(name, ctypes.byref(size), path):
                continue
            package = Path(path.value)
            if package != root / name:
                continue
            exe = package / "app" / "resources" / "codex.exe"
            if exe.is_file() and exe.resolve(strict=True) == exe:
                return str(exe)
    except (AttributeError, OSError, RuntimeError):
        pass
    return None
