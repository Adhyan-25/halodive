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
import launcher
from grammar import interpret, resolve_action
from packets import INPUT, desktop_units
from windows import Window, user


class Commands(unittest.TestCase):
    def test_explicit_google_navigation_never_types_or_plans(self):
        req = dict(
            mode="Background", provider="Offline", spoken=False, explicitBrowserTarget=True,
            hwnd=100, pid=101, started=102, app="chrome",
        )
        for phrase, app, browser, origin in [
            ("go to google.com", "chrome", "chrome", "https://google.com/"),
            ("OPEN https://WWW.GOOGLE.COM/", "msedge", "edge", "https://www.google.com/"),
            ("visit google.com", "firefox", "firefox", "https://google.com/"),
        ]:
            with (
                self.subTest(phrase=phrase),
                patch("dive.app_launch") as launch,
                patch("dive.ask") as ask,
                patch("dive.tell") as log,
                patch("dive.Window") as win,
                patch("dive.next_step") as planner,
            ):
                dive.run(dict(req, text=phrase, app=app))
                launch.assert_called_once_with(browser, True, origin)
                log.assert_called_once_with("launched", f"Opened {origin} in {browser.title()}.", preserveTarget=True)
                for mock in (ask, win, planner):
                    mock.assert_not_called()

        for phrase in (
            "google.com", "type google.com", "open http://google.com",
            "open https://google.com.evil.com", "open https://google.com@evil.com",
            "open https://google.com:443", "open https://google.com/search",
            "open https://google.com?q=test", "open https://google.com/#x",
            "open https://127.0.0.1", "open https://localhost",
            "open google.com and press enter", "open https://google.com\\evil",
        ):
            with self.subTest(phrase=phrase):
                self.assertIsNone(launcher.public_navigation(phrase))

        for overrides, depth, asks in [
            ({"spoken": True}, 0, True), ({"explicitBrowserTarget": False}, 0, True),
            ({"mode": "Drive"}, 0, True), ({"mode": "Preview"}, 0, False),
            ({"mode": "Guide"}, 0, False), ({"app": "notepad"}, 0, True),
            ({"live": True}, 0, True),
            ({"hwnd": 0}, 0, True), ({"pid": 0}, 0, True), ({"started": 0}, 0, True),
            ({}, 1, True),
        ]:
            with (
                self.subTest(overrides=overrides, depth=depth),
                patch("dive.app_launch") as launch,
                patch("dive.ask", side_effect=ValueError("declined")) as ask,
                patch("dive.tell"),
            ):
                args = dict(req, text="open google.com", **overrides)
                if asks:
                    with self.assertRaisesRegex(ValueError, "declined"):
                        dive.run(args, depth=depth)
                    self.assertEqual(ask.call_args.args[0], "confirm")
                else:
                    dive.run(args, depth=depth)
                    ask.assert_not_called()
                launch.assert_called_once_with("https://google.com", False)

    def test_spoken_google_opens_directly_only_in_its_browser(self):
        req = dict(mode="Background", provider="Offline", spoken=True,
                   spokenBrowserTarget=True, hwnd=100, pid=101, started=102, app="chrome")
        for phrase in ("go to google dot com", "Open Google.com."):
            with self.subTest(phrase=phrase), patch("dive.app_launch") as launch, patch("dive.ask") as ask, patch("dive.tell"):
                dive.run(dict(req, text=phrase))
                launch.assert_called_once_with("chrome", True, "https://google.com/")
                ask.assert_not_called()
        for phrase in ("type google dot com", "go to google dot com and press enter",
                       "go to google.com/search", "go to http://google.com"):
            self.assertIsNone(launcher.public_navigation(phrase, spoken=True))
        self.assertIsNone(launcher.public_navigation("go to google dot com"))
        with patch("dive.app_launch") as launch, patch("dive.ask", side_effect=ValueError("declined")) as ask:
            with self.assertRaisesRegex(ValueError, "declined"):
                dive.run(dict(req, text="go to google.com", spokenBrowserTarget=False))
            self.assertEqual(ask.call_args.args[0], "confirm")
            launch.assert_called_once_with("https://google.com", False)

    def test_spoken_browser_launch(self):
        for phrase in [
            "Open Chrome.",
            "open google chrome",
            "Launch Chrome!",
            "please start chrome",
            "open chrome browser",
            "Open, Chrome.",
        ]:
            with (
                patch("launcher.resolve_app", return_value=Path("chrome.exe")),
                patch("launcher.subprocess.Popen") as popen,
                patch("dive.ask") as ask,
                patch("dive.tell"),
                patch("dive.next_step") as plan,
            ):
                popen.return_value.wait.return_value = 0
                dive.run(
                    dict(
                        text=phrase,
                        spoken=True,
                        mode="Background",
                        provider="Offline",
                        hwnd=999,
                        pid=999,
                        app="cmd",
                    )
                )
                self.assertEqual(popen.call_args.args[0], ["chrome.exe"])
                ask.assert_not_called()
                plan.assert_not_called()

    def test_launch_modes(self):
        for mode in ("Preview", "Guide"):
            with (
                patch("launcher.resolve_app", return_value=Path("chrome.exe")),
                patch("launcher.subprocess.Popen") as start,
                patch("dive.tell") as log,
            ):
                dive.run(
                    dict(mode=mode, provider="Offline", spoken=True, text="open chrome")
                )
                log.assert_called_with("preview", "Open chrome")
                start.assert_not_called()
        with (
            patch("dive.ask", side_effect=ValueError("declined")),
            patch("launcher.subprocess.Popen") as start,
            patch("launcher.resolve_app", return_value=Path("chrome.exe")),
        ):
            for phrase in ("open Chrome", "open Chrome and search for pianos"):
                with self.assertRaisesRegex(ValueError, "declined"):
                    dive.run(
                        dict(
                            mode="Background",
                            provider="Offline",
                            spoken=False,
                            text=phrase,
                        )
                    )
            start.assert_not_called()

    def test_launch_scope(self):
        for name in (
            "cmd",
            "chrome --profile-directory=x",
            "file:///x",
            "javascript:abc",
            "powershell.exe",
            "notepad.exe /c",
        ):
            with self.assertRaises(ValueError):
                launcher.app_launch(name, False)
        with self.assertRaises(ValueError):
            dive.check(dict(op="open", text="chrome"), (400, 300), "Drive", True)
        with patch("launcher.candidates", return_value=[]):
            with self.assertRaisesRegex(ValueError, "could not find"):
                launcher.resolve_app("chrome")

    def test_browser_handoff(self):
        self.assertEqual(
            launcher.launch_request("Open Chrome and go to example dot com."),
            ("chrome", "https://example.com", "", False),
        )
        self.assertEqual(
            launcher.launch_request("Open Chrome and search for red cars")[1],
            "https://www.google.com/search?q=red+cars",
        )
        self.assertEqual(
            launcher.launch_request("Switch to Notepad and type hello"),
            ("notepad", None, "type hello", True),
        )
        with (
            patch.object(dive, "Window") as window,
            patch(
                "dive.ask", side_effect=[dict(hwnd=22, pid=12, pointer=[1, 2]), {}]
            ) as ask,
            patch("dive.tell"),
        ):
            window.return_value.size = (800, 400)
            window.return_value.pointer.return_value = (1, 2)
            dive.run(
                dict(
                    text="switch to notepad and type hello",
                    mode="Background",
                    provider="Offline",
                    spoken=True,
                )
            )
            self.assertEqual(window.call_args.args[0]["hwnd"], 22)
            self.assertEqual(
                [c.args[0] for c in ask.call_args_list], ["switch", "confirm"]
            )
            window.return_value.deliver.assert_called_once_with(
                dict(op="type", text="hello"), "Background"
            )

    def test_annotations(self):
        for op in ("highlight", "arrow"):
            action = dict(op=op, x=0, y=0, x2=999, y2=999, text="Here")
            result = dive.check(action, (800, 600), "Guide", True)
            self.assertEqual((result["x2"], result["y2"]), (799, 599))
            with self.assertRaises(ValueError):
                dive.check(dict(action, x2=1000), (800, 600), "Guide", True)

    def test_shortcut_approval(self):
        args = dict(
            text="next tab",
            spoken=True,
            hwnd=333,
            mode="Background",
            provider="Offline",
            pointer=[5, 6],
        )
        with (
            patch.object(dive, "Window") as window,
            patch("dive.ask", side_effect=ValueError("declined")) as ask,
            patch("dive.tell"),
        ):
            window.return_value.size = (500, 300)
            window.return_value.pointer.return_value = (5, 6)
            with self.assertRaisesRegex(ValueError, "declined"):
                dive.run(args)
            self.assertTrue(ask.call_args.kwargs["focus"])
            window.return_value.deliver.assert_not_called()
            ask.side_effect = None
            dive.run(args)
            window.return_value.deliver.assert_called_once_with(
                dict(op="press", keys="control+tab"), "Drive"
            )

    def test_drag_bounds(self):
        action = dict(op="drag", x=0, y=0, x2=999, y2=999)
        checked = dive.check(action, (800, 600), "Drive", True)
        self.assertEqual((checked["x2"], checked["y2"]), (799, 599))
        with self.assertRaises(ValueError):
            dive.check(action, (800, 600), "Background", True)
        with self.assertRaises(ValueError):
            dive.check(dict(action, x2=-1), (800, 600), "Drive", True)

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
        req = dict(
            mode="Background", provider="Offline", spoken=True, hwnd=25, pointer=[1, 2]
        )
        with (
            patch.object(dive, "Window") as window,
            patch("dive.ask") as ask,
            patch("dive.tell"),
        ):
            window.return_value.size = (500, 300)
            window.return_value.pointer.return_value = (1, 2)
            dive.run(dict(req, text="Scroll down."))
            ask.assert_not_called()
            window.return_value.deliver.assert_called_once_with(
                dict(op="scroll", x=1, y=2, dy=360), "Background"
            )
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
