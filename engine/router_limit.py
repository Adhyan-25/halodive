"""Share a model cooldown between ephemeral desktop workers. No keys or task data."""
import hashlib
import os
from pathlib import Path
import tempfile
import time


def _path(model):
    folder = Path(os.environ["LOCALAPPDATA"]) / "Halodive" / "cooldown"
    return folder / hashlib.sha256(model.encode()).hexdigest()


def blocked(model):
    if not model:
        return False
    try:
        return 0 < float(_path(model).read_text("ascii")) - time.time() <= 86400
    except (KeyError, ValueError, OSError):
        return False


def pause(model, retry=None):
    if not model:
        return
    try:
        seconds = int(retry)
    except (TypeError, ValueError):
        seconds = 300
    try:
        dest = _path(model)
        dest.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(dir=dest.parent, delete=False, mode="w") as f:
            f.write(str(time.time() + min(86400, max(1, seconds))))
        os.replace(f.name, dest)
    except (KeyError, OSError):
        pass
