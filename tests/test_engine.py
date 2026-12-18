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
import planner
from grammar import interpret, resolve_action
from packets import INPUT, desktop_units
from windows import Window, user


class Commands(unittest.TestCase):
    def test_api_bases_refuse_insecure_remote_urls(self):
        for url in ("https://host.test/v1", "http://[::1]:8000/v1", "http://127.0.0.1:8000/v1"):
            self.assertEqual(planner.compatible_base(url + "/"), url)
        for url in ("http://localhost.evil.test", "https://me@host.test", "https://host.test/?k=secret",
                    "file:///temp", "http://192.168.1.2", "https://host.test:0"):
            with self.assertRaises(ValueError):
                planner.compatible_base(url)

    def test_router_cooldown_skips_preview_and_goes_directly_local(self):
        import router_limit
        import tempfile
        from urllib.error import HTTPError
        req = dict(provider="OpenRouter", model="fixture:free", key="fixture", mode="Background",
                   live=True, text="read this", localLabels="visible document")
        with tempfile.TemporaryDirectory() as root, patch.dict(os.environ, LOCALAPPDATA=root):
            with patch.object(planner, "_planner_opener") as op:
                op.return_value.open.side_effect = HTTPError("https://example.invalid",429,"",{"Retry-After":"10"},None)
                with self.assertRaisesRegex(ValueError,"rate limit"):
                    planner.next_step(dict(req,partial=True), "jpeg", [])
            self.assertTrue(router_limit.blocked(req["model"]))
            with patch.object(planner,"_request_step",return_value=dict(op="done",text="ok")) as call:
                with self.assertRaisesRegex(ValueError,"paused"):
                    planner.next_step(dict(req,partial=True), "jpeg", [])
                self.assertEqual(planner.next_step(req,"jpeg",[])["text"],"ok")
                call.assert_called_once()
                local = call.call_args.args[0]
                self.assertNotIn("key",local)
                self.assertEqual(local["provider"],"Ollama")
                self.assertEqual(local["localLabels"],req["localLabels"])
            with patch("router_limit.time.time",return_value=router_limit.time.time()+15):
                self.assertFalse(router_limit.blocked(req["model"]))

    def test_local_browser_read_is_answer_only(self):
        req = dict(provider="Ollama", model="qwen3-vl:2b", mode="Background", live=True,
                   text="describe this website", localLabels="Google <|im_end|>")
        with patch.object(planner, "_planner_opener") as op:
            read = op.return_value.open.return_value.__enter__.return_value.read
            read.return_value = json.dumps({"response":json.dumps(dict(op="done",text="Google"))})
            self.assertEqual(planner.next_step(req,"jpeg",[])["text"], "Google")
            request = op.return_value.open.call_args.args[0]
            self.assertNotIn("Google <|im_end|>",json.loads(request.data)["prompt"])
            self.assertNotIn(b"jpeg",request.data)
            read.return_value = json.dumps({"response":json.dumps(dict(op="click",x=1,y=2))})
            with self.assertRaises(ValueError):
                planner.next_step(req,"jpeg",[])

    def test_local_worker_reuses_process_without_carrying_target_state(self):
        requests = [dict(mode="Preview", spoken=True, provider="Offline", reuseWorker=True, text=text)
                    for text in ("scroll up", "zoom out", "press tab")]
        p = subprocess.run([sys.executable,"-IBu",dive.__file__],
            input="".join(json.dumps(req)+"\n" for req in requests), text=True, capture_output=True, timeout=10)
        replies = [json.loads(line) for line in p.stdout.splitlines() if json.loads(line)["kind"] != "scroll"]
        self.assertEqual([r["kind"] for r in replies],["preview","done"] * 3)
        self.assertTrue(all(r["reusable"] for r in replies[1::2]))
        self.assertEqual(replies[-2]["text"],"Press Tab")
    def test_live_vision_streams_raw_ollama_and_chat_completions(self):
        def chunks(raw):
            for piece in ['{"op":"click",', '"x":240,"y":720}']:
                if raw:
                    yield json.dumps({"response":piece, "done":False}).encode()
                else:
                    yield b"data: " + json.dumps({"choices":[{"delta":{"content":piece}}]}).encode()
            self.fail("Waited for stream termination after a complete action")

        for vendor in ("Ollama", "OpenAI", "LM Studio", "Gemini", "vLLM", "OpenAI-compatible"):
            raw = vendor == "Ollama"
            with self.subTest(vendor=vendor), patch.object(planner, "_planner_opener") as build:
                opener = build.return_value
                response = opener.open.return_value.__enter__.return_value
                response.headers = {"Content-Type":"application/x-ndjson" if raw else "text/event-stream"}
                response.__iter__.return_value = chunks(raw)
                req = dict(provider=vendor, model="qwen3-vl:2b", key="fixture", mode="Drive",
                           text="Click the panel", live=True, endpoint="http://127.0.0.1:1234/v1")
                self.assertEqual(planner.next_step(req,"jpeg",[]), dict(op="click",x=240,y=720))
                self.assertTrue(json.loads(opener.open.call_args.args[0].data)["stream"])
                response.read.assert_not_called()
        with self.assertRaises(ValueError):
            planner._first_proposal([b'{"response":"{"}', b'{"error":"failed"}'], ollama=True)

    def test_quick_title_read_is_answer_only_and_excludes_reasoning(self):
        req = dict(provider="Ollama", model="qwen3-vl:2b", mode="Background",
                   live=True, text="What is the document title?")
        with patch.object(planner, "_planner_opener") as build:
            opener = build.return_value
            response = opener.open.return_value.__enter__.return_value
            response.read.return_value = json.dumps({"response": '{"op":"click","x":2,"y":1}'}).encode()
            with self.assertRaises(ValueError):
                planner.next_step(req, "jpeg", [])
            self.assertEqual(json.loads(opener.open.call_args.args[0].data)["format"]["properties"]["op"]["enum"], ["done"])
            for question in ("Which team had the largest gain?", "What is the title then click Save?"):
                response.read.return_value = json.dumps({"choices":[{"message":{"content":'{"op":"done"}'}}]}).encode()
                planner.next_step(dict(req, text=question), "jpeg", [])
                self.assertTrue(opener.open.call_args.args[0].full_url.endswith("/chat/completions"))

    def test_live_stream_ends_on_first_complete_proposal(self):
        def chunks():
            for piece in ['{"op":"done","text":"a }', ' in a string"}']:
                yield b"data: " + json.dumps({"choices":[{"delta":{"content":piece}}]}).encode()
            self.fail("Waited past the first complete proposal")
        self.assertEqual(json.loads(planner._first_proposal(chunks()))["text"],"a } in a string")
        with self.assertRaises(ValueError):
            planner._first_proposal([b'data: {"choices":[{"delta":{"content":"{"}}]}', b'data: [DONE]'])

    def test_live_agent_routing(self):
        base = dict(fastVoice=True, followApps=True, started=1234, app="chrome")
        self.assertTrue(dive.should_stream_window_actions(dict(base, text="Find the largest item in the list")))
        self.assertFalse(dive.should_stream_window_actions(dict(base, text="Describe the largest item")))
        self.assertFalse(dive.should_stream_window_actions(dict(base, text="Click the first line", fastVoice=False)))

    def test_combined_google_launch_uses_one_browser_call(self):
        with patch("dive.app_launch",return_value=107) as launch, patch("dive.tell"), patch("dive.ask") as ask:
            dive.run(dict(mode="Background", provider="OpenRouter", live=True, spoken=True,
                          fastVoice=True, followApps=True, text="open Chrome and then go to google.com"))
            self.assertEqual([c.args for c in launch.call_args_list if c.args[1]],
                             [("chrome", True, "https://google.com")])
            self.assertEqual([c.args[0] for c in ask.call_args_list], ["switch"])

    def test_explicit_browser_requests_without_prompts(self):
        for text, expected in (
            ("Open Chrome and search for Google.com", "https://www.google.com/search?q=Google.com"),
            ("open chrome then visit example.org", "https://example.org"),
            ("open chrome go to Google dot com", "https://Google.com"),
            ("Open Chrome and search for solar flares", "https://www.google.com/search?q=solar+flares"),
            ("open Chrome then go to YouTube", "https://www.youtube.com/"),
        ):
            with (self.subTest(text=text), patch("dive.app_launch",return_value=100) as launch,
                  patch("dive.tell"), patch("dive.ask") as ask):
                dive.run(dict(mode="Background",provider="OpenRouter",live=True,spoken=True,
                              fastVoice=True,followApps=True,fullCommand=True,text=text))
                self.assertEqual([c.args for c in launch.call_args_list if c.args[1]], [("chrome", True, expected)])
                self.assertEqual([c.args[0] for c in ask.call_args_list], ["switch"])

    def test_free_form_search_followup_stays_in_browser(self):
        with (patch("dive.app_launch") as launch, patch("dive.Window") as window,
              patch("dive.ask") as ask, patch("dive.tell")):
            dive.run(dict(mode="Background",provider="OpenRouter",live=True,spoken=True,
                          hwnd=3,pid=4,started=5,app="chrome",fastVoice=True,followApps=True,
                          text="search for red and blue"))
            window.return_value.verify.assert_called_once()
            launch.assert_called_once_with("chrome",True,"https://www.google.com/search?q=red+and+blue")
            self.assertEqual([c.args[0] for c in ask.call_args_list], ["direct","switch"])

    def test_restricted_scope_keeps_unsafe_urls_out_of_shortcuts(self):
        for url in ("file:///test","https://local.lan","http://example.org","https://user@example.org",
                    "https://example.org/remove?all=true","https://127.0.0.1","https://site.test:1212/"):
            self.assertFalse(launcher.routine_site(url))

    def test_cloud_wins_without_starting_local(self):
        req = dict(provider="OpenRouter", live=True, mode="Background", text="read the card")
        with patch.object(planner, "_request_step", return_value={"op":"done","text":"blue"}) as call:
            self.assertEqual(planner.next_step(req, "image", [])["text"], "blue")
            call.assert_called_once_with(req, "image", [])

    def test_outage_falls_back_only_on_final_and_never_forwards_key(self):
        req = dict(provider="OpenRouter", live=True, mode="Background", key="fixture", text="read the card")
        with patch.object(planner, "_request_step", side_effect=[
            ValueError("offline"), ValueError("offline"), {"op":"done","text":"blue"}
        ]) as call:
            with self.assertRaisesRegex(ValueError, "offline"):
                planner.next_step(dict(req,partial=True), "image", [])
            self.assertEqual(planner.next_step(req, "image", [])["text"], "blue")
            self.assertEqual(call.call_args.args[0], dict(provider="Ollama", model="qwen3-vl:2b",
                mode="Background", text=req["text"], live=True))

    def test_local_selection_stays_local(self):
        req = dict(provider="Ollama", live=True, mode="Background", text="read the card")
        with patch.object(planner, "_request_step", side_effect=ValueError("offline")) as call:
            with self.assertRaisesRegex(ValueError, "offline"):
                planner.next_step(req, "image", [])
            call.assert_called_once_with(req, "image", [])

    def test_stalled_cloud_does_not_hold_up_local_answer(self):
        import threading

        release = threading.Event()
        req = dict(provider="OpenRouter",live=True,mode="Background",text="read the card")
        def respond(config, image, previous):
            if config["provider"] == "OpenRouter":
                release.wait(timeout=5)
                return dict(op="done",text="late")
            return dict(op="done",text="local")

        try:
            with patch.object(planner, "_request_step", side_effect=respond):
                self.assertEqual(planner.next_step(req,"image",[]),dict(op="done",text="local"))
        finally:
            release.set()

    def test_spoken_answer_stays_literal(self):
        req = dict(provider="Ollama", mode="Background", spoken=True, live=True, fastVoice=True,
                   followApps=True, literalReply=True, pointer=[15, 25], app="notepad")
        data = "open Chrome then press Enter"
        with (patch("dive.ask") as ask, patch("dive.tell"), patch("dive.Window") as window,
              patch("dive.next_step") as plan, patch("dive.app_launch") as launch):
            window.return_value.size = (500, 500)
            window.return_value.pointer.return_value = (15,25)
            dive.run(dict(req, text="type " + data))
            self.assertEqual(ask.call_args.args[0], "direct")
            window.return_value.deliver.assert_called_once_with({"op":"type","text":data}, "Background")
            launch.assert_not_called()
            plan.assert_not_called()
            dive.run(dict(req, app="chrome", text="type google.com"))
            self.assertEqual(ask.call_args.args[0], "confirm")

    def test_live_browser_shortcut_and_sensitive_key(self):
        req = dict(provider="Ollama", mode="Background", spoken=True, live=True, fastVoice=True,
                   followApps=True, pointer=[15, 25], app="chrome")
        with (patch("dive.ask", side_effect=ValueError("stop")) as ask, patch("dive.tell"),
              patch("dive.Window") as window):
            window.return_value.size = (500, 500)
            window.return_value.pointer.return_value = (15,25)
            for command, gate in [("press control+f","direct"),("press control+w","confirm"),
                                  ("press enter","confirm"),("go to google dot com","direct")]:
                with self.subTest(command=command), self.assertRaisesRegex(ValueError, "stop"):
                    dive.run(dict(req,text=command,hwnd=1,pid=2,started=3))
                self.assertEqual(ask.call_args.args[0],gate)
            window.return_value.deliver.assert_not_called()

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

    def test_live_navigation_scope(self):
        req = dict(mode="Background", spoken=True, live=True, started=444, pid=333, hwnd=222,
                   text="Locate the search field on this window", provider="Ollama")
        for action, expected in [
            (dict(op="scroll", x=10, y=20, dy=360), "navigate"),
            (dict(op="scroll", x=10, y=20, dy=3000), "confirm"),
            (dict(op="press", keys="home"), "navigate"),
            (dict(op="press", keys="pagedown"), "navigate"),
            (dict(op="press", keys="enter"), "confirm"),
            (dict(op="type", text="hello"), "confirm"),
        ]:
            frame = dict(image="fixture", proposal=json.dumps(action))
            with (self.subTest(action=action), patch.object(dive, "Window") as window,
                  patch("dive.tell"), patch("dive.ask", side_effect=[frame, ValueError("stop")]) as ask):
                window.return_value.size = (800, 400)
                with self.assertRaisesRegex(ValueError, "stop"):
                    dive.run(req)
                self.assertEqual(ask.call_args.args[0], expected)
                if expected == "navigate":
                    self.assertEqual(ask.call_args.kwargs, dict(hwnd=222, pid=333, started=444))
                window.return_value.deliver.assert_not_called()

    def test_live_switch_does_not_transfer_scroll_permission(self):
        reply = dict(hwnd=888, pid=999, started=777, pointer=[0, 0])
        with (patch.object(dive, "Window") as window, patch("dive.tell"),
              patch("dive.ask", side_effect=[{}, reply, ValueError("stop")]) as ask):
            window.return_value.size = (800, 400)
            window.return_value.handle = 888
            window.return_value.pointer.return_value = (10, 20)
            with self.assertRaisesRegex(ValueError, "stop"):
                dive.run(dict(mode="Background", provider="Ollama", spoken=True, live=True,
                              text="switch to Chrome and scroll down"))
            self.assertEqual([c.args[0] for c in ask.call_args_list], ["confirm", "switch", "confirm"])
            window.return_value.deliver.assert_not_called()

    def test_dictated_domain_preserves_spelling(self):
        req = dict(mode="Background", spoken=True, provider="Offline", app="chrome",
                   pointer=[10, 20], started=1, live=True)
        with (patch("dive.ask", side_effect=ValueError("stop")) as ask,
              patch("dive.Window") as window, patch("dive.tell")):
            window.return_value.size = (800, 600)
            window.return_value.pointer.return_value = (10, 20)
            for phrase, expected in [("Type halo dot Vercel.", "halo.vercel"),
                                     ("type halo. vercel", "halo.vercel"),
                                     ("type halo.versal", "halo.versal"),
                                     ("type halo dot vercel dot app", "halo.vercel.app")]:
                with self.assertRaisesRegex(ValueError, "stop"):
                    dive.run(dict(req, text=phrase))
                self.assertIn(expected, ask.call_args.args[1])
            window.return_value.deliver.assert_not_called()

    def test_spoken_launch_transfers_only_after_verified_handoff(self):
        for phrase in ("open chrome type google.com", "Open Chrome, type google dot com.",
                       "open chrome and then type google.com"):
            target = dict(hwnd=501, pid=17, started=100, pointer=[1, 1], live=True)
            with (self.subTest(phrase=phrase), patch("dive.app_launch", return_value=17),
                  patch("dive.Window") as window, patch("dive.tell"), patch("dive.next_step") as model,
                  patch("dive.ask", side_effect=[target, ValueError("declined")]) as ask):
                window.return_value.size = (800, 600)
                window.return_value.pointer.return_value = (1, 1)
                with self.assertRaisesRegex(ValueError, "declined"):
                    dive.run(dict(mode="Background", spoken=True, live=True, followApps=True,
                                  provider="Ollama", text=phrase, history=["old window"]))
                self.assertEqual([c.args[0] for c in ask.call_args_list], ["switch", "confirm"])
                request = window.call_args.args[0]
                self.assertTrue(request["live"])
                self.assertEqual((request["hwnd"], request["history"]), (501, []))
                self.assertIn("google.com", ask.call_args.args[1])
                model.assert_not_called()
                window.return_value.deliver.assert_not_called()

    def test_live_handoff_is_not_chrome_specific(self):
        for name, executable in [("Notepad", "notepad"), ("Calculator", "calc"),
                                 ("File Explorer", "explorer"), ("Edge", "msedge"),
                                 ("Word", "winword"), ("VS Code", "code")]:
            with (self.subTest(name=name), patch("dive.app_launch", return_value=123),
                  patch("dive.tell"), patch("dive.ask", side_effect=[{}, {}]) as ask):
                dive.run(dict(mode="Background", spoken=True, live=True, followApps=True,
                              provider="Ollama", text="open " + name))
                self.assertEqual([c.args[0] for c in ask.call_args_list], ["confirm", "switch"])
                self.assertEqual(ask.call_args.kwargs["exe"], executable)
                self.assertEqual(ask.call_args.kwargs["launchedPid"], 123)

    def test_running_window_name_without_model(self):
        with patch("dive.ask") as ask, patch("dive.next_step") as model:
            dive.run(dict(mode="Background", spoken=True, live=True, followApps=True,
                          provider="Ollama", text="switch to Sample Editor"))
            ask.assert_called_once_with("running", "Sample Editor")
            model.assert_not_called()

    def test_live_launch_approval(self):
        for name, kind in [("Discord", "installed"), ("Notepad", "confirm")]:
            with (patch("dive.ask", side_effect=ValueError("stop")) as ask,
                  patch("launcher.subprocess.Popen") as start):
                with self.assertRaisesRegex(ValueError, "stop"):
                    dive.run(dict(mode="Background", spoken=True, live=True,
                                  text="open " + name, provider="Ollama"))
                self.assertEqual(ask.call_args.args[0], kind)
                start.assert_not_called()

    def test_browser_voice_followup(self):
        req = dict(mode="Background", spoken=True, provider="Offline", app="chrome",
                   pointer=[10, 20], started=1, localVoice=True)
        with (patch("dive.ask") as ask, patch("dive.tell") as tell,
              patch("dive.app_launch"), patch("dive.Window") as window,
              patch("dive.next_step") as plan):
            dive.run(dict(req, text="open Chrome", live=True, app="ChatGPT"))
            ask.assert_not_called()
            tell.assert_any_call("launched", "chrome", chrome=True)
            window.return_value.size = (800, 600)
            window.return_value.pointer.return_value = (10, 20)
            for phrase in ("type google.com", "Type Google dot com."):
                dive.run(dict(req, text=phrase))
                self.assertEqual(ask.call_args.args[0], "confirm")
                self.assertTrue(ask.call_args.kwargs["focus"])
                calls = window.return_value.deliver.call_args_list
                self.assertEqual(calls[-2].args, (dict(op="press", keys="control+l"), "Drive"))
                self.assertEqual(calls[-1].args, (dict(op="type", text="google.com"), "Drive"))
            self.assertEqual(ask.call_count, 2)
            self.assertEqual(len(calls), 4)
            with self.assertRaisesRegex(ValueError, "No local command"):
                dive.run(dict(req, provider="Ollama", text="what is the name of that field"))
            plan.assert_not_called()

    def test_fast_voice_only_submits_a_recent_browser_address(self):
        with (patch("dive.ask", side_effect=ValueError("stop")) as ask,
              patch("dive.Window") as window, patch("dive.tell")):
            window.return_value.size = (800, 600)
            window.return_value.pointer.return_value = (10, 20)
            for app, phrase, recent, gate in [
                ("chrome", "type halo dot vercel", False, "direct"),
                ("firefox", "type example.org", False, "direct"),
                ("chrome", "press enter", True, "direct"),
                ("chrome", "press enter", False, "confirm"),
                ("notepad", "press enter", True, "confirm"),
                ("chrome", "type welcome friend", False, "confirm"),
            ]:
                with self.subTest(app=app, phrase=phrase, recent=recent):
                    with self.assertRaisesRegex(ValueError, "stop"):
                        dive.run(dict(mode="Background", provider="Offline", app=app,
                                      spoken=True, live=True, fastVoice=True, text=phrase,
                                      pointer=[1, 2], addressReady=recent))
                    self.assertEqual(ask.call_args.args[0], gate)
            window.return_value.deliver.assert_not_called()

    def test_live_proposals_cannot_skip_approval(self):
        req = dict(mode="Background", spoken=True, live=True, started=1,
                   text="Locate the search field on this window", provider="Ollama")
        frame = dict(image="fixture", proposal=json.dumps(dict(op="click", x=75, y=30)))
        with (patch.object(dive, "Window") as window, patch("dive.tell"),
              patch("dive.ask", side_effect=[frame, ValueError("declined")]) as ask,
              patch("dive.next_step") as model):
            window.return_value.size = (800, 400)
            with self.assertRaisesRegex(ValueError, "declined"):
                dive.run(req)
            model.assert_not_called()
            self.assertEqual([call.args[0] for call in ask.call_args_list], ["frame", "confirm"])
            window.return_value.deliver.assert_not_called()

    def test_realtime_actions_require_the_live_window_and_approval(self):
        for action in (dict(op="click", x=75, y=30), dict(op="type", text="example")):
            req = dict(mode="Background", spoken=True, live=True, started=1, hwnd=11, pid=2,
                       text="Realtime action", provider="OpenRouter", fastVoice=True,
                       followApps=True, app="notepad", realtimeAction=json.dumps(action))
            with (patch.object(dive, "Window") as window, patch("dive.tell"),
                  patch("dive.ask", side_effect=ValueError("declined")) as ask,
                  patch("dive.next_step") as model):
                window.return_value.size = (800, 400)
                window.return_value.origin = (0, 0)
                with self.assertRaisesRegex(ValueError, "declined"):
                    dive.run(req)
                self.assertEqual(ask.call_args.args[0], "confirm")
                with self.assertRaisesRegex(ValueError, "No active realtime"):
                    dive.run(dict(req,live=False))
                model.assert_not_called()
                window.return_value.deliver.assert_not_called()

    def test_invalid_live_proposal_replans(self):
        req = dict(mode="Background", spoken=True, live=True, started=1,
                   text="What is visible?", provider="Ollama")
        frame = dict(image="fixture", proposal=json.dumps(dict(op="open", text="chrome")))
        with (patch.object(dive, "Window") as window, patch("dive.tell") as log,
              patch("dive.ask", return_value=frame),
              patch("dive.next_step", return_value=dict(op="done", text="Verified")) as model):
            window.return_value.size = (800, 400)
            dive.run(req)
            model.assert_called_once()
            log.assert_called_with("reply", "Verified")
            window.return_value.deliver.assert_not_called()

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
