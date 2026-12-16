import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))

import ctypes as c
import json
import os
import subprocess
import unittest
from ctypes import wintypes as w
from unittest.mock import patch

import dive
from grammar import interpret, resolve_action
from packets import INPUT, desktop_units
from windows import Window, user


class Commands(unittest.TestCase):
    def test_phrases(self):
        for phrase, verb in [
            ("hey halodive, scroll down", "scroll"),
            ("Open Notepad", "open"),
            ("next tab", "press"),
            ("zoom out", "press"),
            ("right click", "click"),
            ('type "testing 123!"', "type"),
        ]:
            self.assertEqual(interpret(phrase).kind, verb)
        self.assertIsNone(interpret("type a reply to Ana"))
        self.assertIsNone(interpret("open the settings and change a value"))
        self.assertEqual(interpret("press ctrl+t").keys, ("control", "t"))
        self.assertEqual(interpret("go back", app="msedge").keys, ("alt", "left"))
        self.assertIsNone(interpret("go back", app="notepad"))

    def test_scroll_repeat(self):
        def more(t):
            return interpret("a little more", last_scroll=(0, 0, 360), now=t)

        self.assertEqual(resolve_action(more(12), 800, 600)["dy"], 180)
        self.assertIsNone(more(16))
        self.assertEqual(resolve_action(interpret("page up"), 800, 600)["dy"], -510)

    def test_windows_coordinates(self):
        self.assertEqual(c.sizeof(INPUT), 40)
        self.assertEqual(desktop_units(-100, 49, -100, 0, 200, 50), (0, 65535))
        self.assertEqual(
            dive.check(dict(op="click", x=999, y=999), (40, 70), "Drive", True)["y"], 69
        )

    def test_reject(self):
        for action in [
            dict(op="open", text="https://example.org"),
            dict(op="shell"),
            dict(op="type", text="a\nb"),
            dict(op="press", keys="win+r"),
            dict(op="click", x=-1, y=0),
            dict(op="press", keys="control+f"),
        ]:
            with self.assertRaises(ValueError):
                dive.check(action, (400, 500), "Background", True)
        with self.assertRaises(ValueError):
            dive.check(dict(op="open", text="cmd.exe"), (100, 100), "Drive")

    def test_no_input(self):
        for mode in ("Guide", "Preview"):
            with (
                patch.object(Window, "deliver") as post,
                patch("dive.next_step") as model,
                patch("dive.tell"),
            ):
                dive.run(dict(text="scroll down", mode=mode, provider="OpenAI"))
                post.assert_not_called()
                model.assert_not_called()

    def test_requires_target(self):
        with self.assertRaises(ValueError):
            dive.run(dict(text="type hello", mode="Background", provider="Offline"))

    def test_spoken_scroll_only(self):
        req = dict(mode="Background", provider="Offline", spoken=True, hwnd=25, pointer=[1,2])
        with patch.object(dive, "Window") as window, patch("dive.ask") as ask, patch("dive.tell"):
            window.return_value.size = (500, 300)
            window.return_value.pointer.return_value = (1, 2)
            dive.run(dict(req, text="Scroll down."))
            ask.assert_not_called()
            window.return_value.deliver.assert_called_once_with(
                dict(op="scroll", x=1, y=2, dy=360), "Background")
            dive.run(dict(req, text="Type hello"))
            dive.run(dict(req, text="Scroll down", spoken=False))
            dive.run(dict(req, text="Scroll down", mode="Drive"))
            self.assertEqual(ask.call_count, 3)

    def test_loop(self):
        req = dict(
            text="What is on screen?", mode="Background", provider="Ollama", hwnd=25
        )
        with (
            patch.object(dive, "Window") as window,
            patch("dive.ask", return_value={"image": "test"}) as ask,
            patch("dive.tell"),
            patch(
                "dive.next_step",
                side_effect=[dict(op="press", keys="down"), dict(op="done", text="ok")],
            ),
        ):
            dive.run(req)
            self.assertEqual(
                [call.args[0] for call in ask.call_args_list],
                ["frame", "confirm", "frame"],
            )
            window.return_value.deliver.assert_called_once()

    def test_denial(self):
        req = dict(
            text="type hello", mode="Drive", provider="Offline", hwnd=25, pointer=[1, 2]
        )
        with (
            patch.object(dive, "Window") as window,
            patch("dive.ask", side_effect=ValueError("declined")),
        ):
            window.return_value.size = (400, 300)
            window.return_value.pointer.return_value = (1, 2)
            with self.assertRaises(ValueError):
                dive.run(req)
            window.return_value.deliver.assert_not_called()

    def test_real_background(self):
        # A private off-screen edit control created and destroyed by this test.
        user.CreateWindowExW.restype = w.HWND
        h = user.CreateWindowExW(
            0x08000080, "EDIT", "", 0x90000000, -20000, -20000, 300, 120, 0, 0, 0, 0
        )
        self.assertTrue(h)
        try:
            target = Window(dict(hwnd=h, pid=os.getpid()))
            with self.assertRaises(ValueError):
                Window(dict(hwnd=h, pid=os.getpid() + 1))
            target.deliver(dict(op="type", text="Halodive 42"), "Background")
            msg = w.MSG()
            while user.PeekMessageW(c.byref(msg), w.HWND(h), 0, 0, 1):
                user.DispatchMessageW(c.byref(msg))
            value = c.create_unicode_buffer(100)
            user.GetWindowTextW(w.HWND(h), value, 100)
            self.assertEqual(value.value, "Halodive 42")
        finally:
            user.DestroyWindow(w.HWND(h))

    def test_process(self):
        for phrase in [
            "scroll down",
            "zoom in",
            "open Notepad",
            "press ctrl+t",
            'type "café"',
        ]:
            req = dict(text=phrase, mode="Preview", provider="Offline")
            p = subprocess.run(
                [sys.executable, "-IB", str(Path(dive.__file__))],
                input=json.dumps(req) + "\n",
                text=True,
                capture_output=True,
                timeout=10,
            )
            self.assertEqual(p.returncode, 0, p.stdout + p.stderr)
            self.assertEqual(json.loads(p.stdout.splitlines()[0])["kind"], "preview")


if __name__ == "__main__":
    unittest.main()
