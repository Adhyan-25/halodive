"""An offline preview should not initialize provider networking."""
import subprocess
import sys
import unittest
from pathlib import Path


class OfflineWorkerStartup(unittest.TestCase):
    @unittest.skipUnless(sys.platform == "win32", "the desktop worker needs Windows")
    def test_offline_preview_leaves_http_unloaded(self):
        source = (
            "import sys; sys.path.insert(0, '.'); import dive; "
            "dive.run(dict(mode='Preview', provider='Offline', text='scroll down')); "
            "assert 'urllib.request' not in sys.modules"
        )
        result = subprocess.run(
            [sys.executable, "-IB", "-c", source],
            cwd=Path(__file__).resolve().parents[1] / "engine",
            capture_output=True, text=True, timeout=15,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("Scroll down 360", result.stdout)


if __name__ == "__main__":
    unittest.main()
