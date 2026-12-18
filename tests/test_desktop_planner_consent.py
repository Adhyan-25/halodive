"""The desktop planner must request consent before importing its heavy runtime."""
import asyncio
import builtins
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
import agent


class DesktopPlannerConsent(unittest.TestCase):
    def test_consent_precedes_planner_import_and_native_launch(self):
        for approve in (False, True):
            with self.subTest(approve=approve):
                events = []
                real_import = builtins.__import__
                def record_import(name, *args, **kwargs):
                    if name in {"websockets.asyncio.server", "halodive.config", "halodive.server"}:
                        events.append("planner")
                        raise RuntimeError("planner probe")
                    return real_import(name, *args, **kwargs)

                def consent(kind, *args, **kwargs):
                    self.assertEqual(kind, "agent")
                    events.append("consent")
                    if not approve:
                        raise ValueError("refused")

                request = {"provider": "Ollama", "app": "Fixture", "pid": 1, "started": 1}
                client = Mock()
                client.is_file.return_value = True
                with patch("builtins.__import__", side_effect=record_import), \
                     patch("agent.asyncio.create_subprocess_exec") as spawn:
                    with self.assertRaisesRegex(RuntimeError if approve else ValueError,
                                                "planner probe" if approve else "refused"):
                        asyncio.run(agent.run_agent(request, consent, Mock(), client=client))
                    spawn.assert_not_called()
                self.assertEqual(events, ["consent", "planner"] if approve else ["consent"])


if __name__ == "__main__":
    unittest.main()
