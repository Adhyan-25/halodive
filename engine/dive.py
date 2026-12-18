"""Desktop task pipe. Live view may retain a planner between spoken turns."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import json
import re

from decider import QuickSession, decide, simple_question
from grammar import Request, interpret, read_chord, resolve_action
from launcher import (APPS, BROWSERS, app_key, app_launch, browser_request, launch_request,
                      public_navigation, routine_site)
from planner import ENDPOINTS, next_step
from windows import Window


class VoiceWorker:
    """One event loop owns the planner, Codex client and HTTP connection pools."""

    def __init__(self):
        self.runner = None
        self.session = None
        self.owner = None
        self.prepared = None
        self.quick = QuickSession()

    def submit(self, fn, *args):
        # All event-loop work stays on one thread. UI lookup, shortcuts and
        # app launches can run on the pipe thread during an expensive import.
        if self.owner is None:
            from concurrent.futures import ThreadPoolExecutor
            self.owner = ThreadPoolExecutor(max_workers=1, thread_name_prefix="planner")
        return self.owner.submit(fn, *args)

    def prepare_planner(self, info):
        allowed = {"provider", "model", "endpoint", "language", "localVision",
                   "fullCommand", "autoPointer", "hasKey", "hwnd", "pid", "started", "app"}
        if isinstance(info, dict) and set(info) == allowed and info["provider"] in ENDPOINTS:
            self.submit(self._prepare, info)

    def _prepare(self, info):
        try:
            import asyncio
            from agent import prepare_session
            if self.runner is None:
                self.runner = asyncio.Runner()
            if self.prepared is not None:
                self.runner.run(self.prepared.close())
                self.prepared = None
            self.prepared = self.runner.run(prepare_session(info))
        except Exception:
            # No task has been submitted. The first real request can start
            # normally if the target was slow or the idle client exited.
            self.prepared = None

    def prepare_answer(self, message):
        """A one-way, text-only preview from Live view. Never dispatch a task."""
        if set(message) != {"prepareAnswer", "answerTurn"}:
            return
        text, turn = message["prepareAnswer"], message["answerTurn"]
        if isinstance(text, str) and 0 < len(text) <= 120 and type(turn) is int:
            self.quick.prepare(text, turn)

    def bind(self, req):
        if self.session is None:
            return
        from agent import live_scope
        if self.session.scope != live_scope(req):
            self.close()

    def plan(self, req):
        self.bind(req)
        self.submit(self._plan, req).result()

    def _plan(self, req):
        import asyncio
        from agent import run_agent

        if self.runner is None:
            self.runner = asyncio.Runner()
        if self.session is None:
            self.session, self.prepared = self.prepared, None
        options = {"session": self.session} if self.session is not None else {}
        self.session = self.runner.run(run_agent(req, ask, tell, **options))

    def read(self):
        if self.owner is None:
            return sys.stdin.buffer.readline()
        # Keep preparation and Codex notifications progressing while the pipe
        # is idle. Never queue a local shortcut behind the planner's startup.
        from concurrent.futures import Future
        wake = Future()
        idle = self.submit(self._idle, wake)
        try:
            return sys.stdin.buffer.readline()
        finally:
            wake.set_result(None)
            idle.cancel()

    def _idle(self, wake):
        import asyncio
        if self.runner is not None and not wake.done():
            async def wait():
                await asyncio.wrap_future(wake)
            self.runner.run(wait())

    def chatgpt_step(self, req, system, text, frame, model):
        return self.submit(self._chatgpt_step, req, system, text, frame, model).result()

    def _chatgpt_step(self, req, system, text, frame, model):
        import asyncio
        from agent import live_scope
        from halodive.providers import chatgpt
        scope = live_scope(req)
        session = self.session or self.prepared
        provider = None
        if scope and session and scope == session.scope and session.connected():
            peer, = session.hub.sessions
            provider = peer.desktop_provider("chatgpt:" + model)
        if self.runner is None:
            self.runner = asyncio.Runner()
        return self.runner.run(chatgpt.plan_json(system, text, frame, model=model, provider=provider))

    def close(self):
        self.quick.close()
        if self.owner is not None:
            try:
                self.submit(self._shutdown).result()
            finally:
                self.owner.shutdown()
                self.owner = None

    def _shutdown(self):
        if self.runner is None:
            return
        try:
            if self.prepared is not None:
                self.runner.run(self.prepared.close())
                self.prepared = None
            if self.session is not None:
                self.runner.run(self.session.close())
            if "halodive.providers._http" in sys.modules:
                from halodive.providers._http import aclose_all
                self.runner.run(aclose_all())
        finally:
            self.runner.close()
            self.runner = self.session = None


def tell(kind, text, **details):
    print(json.dumps(dict(kind=kind, text=text, **details)), flush=True)


def ask(kind, text, **details):
    tell(kind, text, **details)
    answer = json.loads(sys.stdin.buffer.readline())
    if not answer.get("ok"):
        raise ValueError(answer.get("error") or "Stopped. No further input sent.")
    return answer


def check(action, size, mode, model=False):
    if not isinstance(action, dict):
        raise ValueError("Expected one action.")
    op = action.get("op")
    clean = {"op": op}
    if op in ("click", "point", "scroll", "highlight", "arrow", "drag", "move"):
        for index, axis in enumerate("xy"):
            n = action.get(axis)
            span = size[index]
            if type(n) != int or not 0 <= n < (1000 if model else span):
                raise ValueError("Point outside the selected window.")
            clean[axis] = round(n * (span - 1) / 999) if model else n
            if op in ("highlight", "arrow", "drag"):
                end = action.get(axis + "2")
                if type(end) != int or not 0 <= end < (1000 if model else span):
                    raise ValueError("Annotation outside the selected window.")
                clean[axis + "2"] = round(end * (span - 1) / 999) if model else end
    if op in ("drag", "move"):
        if mode == "Background":
            raise ValueError("Use Drive to move the pointer or drag.")
    elif op == "click":
        button = action.get("button", "left")
        count = action.get("count", 1)
        if button not in ("left", "right") or type(count) != int or count not in (1, 2):
            raise ValueError("Unsupported mouse input.")
        clean.update(button=button, count=count)
    elif op == "scroll":
        dy = action.get("dy")
        if type(dy) != int or not 1 <= abs(dy) <= 36000:
            raise ValueError("Invalid scroll distance.")
        clean.update(dy=dy)
    elif op == "press":
        keys = read_chord(action.get("keys", ""))
        if (
            not keys
            or len(keys) > 4
            or set(keys)
            in ({"alt", "tab"}, {"control", "escape"}, {"control", "shift", "escape"})
        ):
            raise ValueError("Unsupported shortcut.")
        if len(keys) > 1 and mode == "Background":
            raise ValueError("Keyboard shortcuts with modifiers need Drive mode.")
        clean["keys"] = "+".join(keys)
    elif op in ("done", "point", "highlight", "arrow", "type", "open"):
        text = action.get("text")
        if not isinstance(text, str) or not text.strip() or len(text) > 2000:
            raise ValueError("Missing or oversized text.")
        if op in ("type", "open") and not text.isprintable():
            raise ValueError("Only a single line of plain text is allowed.")
        if op == "open":
            if model:
                raise ValueError("Only direct requests can open apps and websites.")
            app_launch(text, False)
        clean.update(text=text)
    else:
        raise ValueError("Unsupported action. Nothing was sent.")
    return clean


def describe(a):
    op = a["op"]
    if op in ("done", "point", "highlight", "arrow"):
        return a["text"]
    if op == "press":
        return "Press " + a["keys"].replace("+", " + ").title()
    if op == "drag":
        return f"Drag from ({a['x']}, {a['y']}) to ({a['x2']}, {a['y2']})"
    if op == "move":
        return f"Move pointer to ({a['x']}, {a['y']})"
    if op in ("open", "type"):
        return op.title() + " “" + a["text"] + "”"
    where = f" at ({a['x']}, {a['y']})"
    if op == "scroll":
        direction = "down" if a["dy"] > 0 else "up"
        return f"Scroll {direction} {abs(a['dy'])} px" + where
    return ("Double " if a["count"] == 2 else "") + a["button"] + " click" + where


def routine_navigation(action):
    return (action["op"] == "scroll" and abs(action["dy"]) <= 2400) or (
        action["op"] == "press" and action["keys"] in {"pageup", "pagedown", "home", "end"}
    )


def should_stream_window_actions(req):
    """Stream changed window frames to the Halodive desktop worker and
    dispatch lines for interactive requests. Read-only answers keep the
    speculative, single-image local/cloud path."""
    if not (req.get("fastVoice") and req.get("followApps") and req.get("started")):
        return False
    if req.get("app", "").lower() == "applicationframehost":
        return False
    question = re.match(
        r"^(?:what|where|how|who|which|when|why|tell me|describe|summari[sz]e|"
        r"explain|read|identify|compare|translate|list|show me|is there|does this)\b",
        req["text"].strip(), re.I,
    )
    return not question


def run(req, depth=0, *, worker=None):
    mode, vendor, text = req["mode"], req["provider"], req["text"].strip()
    interactive = mode in ("Background", "Drive")
    full = req.get("fullCommand") is True and interactive
    hands_free = interactive and req.get("spoken") is True and req.get("fastVoice") is True
    user_command = not req.get("literalReply") and req.get("realtimeAction") is None
    if (
        mode not in ("Preview", "Guide", "Background", "Drive")
        or not text
        or len(text) > 4000
    ):
        raise ValueError("Invalid task.")
    if user_command and depth == 0:
        enabled = req.get("quickQuestions") is True
        answer = decide(text, enabled and worker is None)
        if answer is None and enabled and worker is not None and simple_question(text):
            tell("status", "Quick answer · Qwen3 0.6B")
            answer = worker.quick.answer(text, req.get("answerTurn"))
        if answer is not None:
            tell("reply", answer)
            return
    if (
        depth == 0
        and interactive and user_command
        and (((req.get("spoken") is False and req.get("explicitBrowserTarget") is True
                or req.get("spoken") is True and req.get("spokenBrowserTarget") is True)
              and not req.get("live") and mode == "Background")
             or (req.get("live") and req.get("fastVoice") and req.get("spoken") is True))
        and all(req.get(field) for field in ("hwnd", "pid", "started"))
    ):
        browser = req.get("app", "").lower()
        browser = "edge" if browser == "msedge" else browser
        url = public_navigation(text, spoken=req.get("spoken") is True)
        if not url and (full or hands_free):
            candidate = browser_request(text)
            if routine_site(candidate):
                url = candidate
        if browser in BROWSERS and url:
            if req.get("live"):
                Window(req).verify()
                ask("direct", "Open " + url + " in " + browser, focus=False)
            app_launch(browser, True, url)
            if req.get("live"):
                target = ask("switch", browser, exe=APPS[browser][0][:-4], wait=True,
                             launchedPid=0)
                if worker and worker.session:
                    worker.bind(dict(req, hwnd=target["hwnd"], pid=target["pid"], started=target["started"]))
            tell("launched", f"Opened {url} in {browser.title()}.", preserveTarget=True)
            return
    literal = req.get("literalReply") is True
    if literal:
        if not text.startswith("type ") or not req.get("fastVoice"):
            raise ValueError("Expected a spoken request to type the previous answer.")
        intent = Request("type", text=text[5:])
    else:
        intent = interpret(
            text, app=req.get("app"), last_scroll=req.get("scroll"), now=req.get("now")
        )
    # Launch commands aren't input into a previously selected window.
    launch = launch_request(text) if user_command and not (intent and intent.kind == "press") else None
    if user_command and not launch and (full or hands_free):
        url = browser_request(text)
        if routine_site(url):
            launch = (url, None, "", False)
    if not launch and not intent and req.get("followApps") and req.get("spoken"):
        running = re.fullmatch(r"(?:please\s+)?switch to\s+(.{1,100})", text, re.I)
        if running and interactive:
            ask("running", running[1].strip(" .!?"))
            if worker and worker.session:
                worker.close()
            return
    if not launch and intent and intent.kind == "open":
        launch = (intent.text, None, "", False)
    if launch and depth >= 4 and not full:
        raise ValueError("Stopped at the four-app limit.")
    if launch:
        name, url, follow, switch = launch
        if not switch and app_key(name) not in APPS and not name.lower().startswith(("https://", "http://")):
            if mode in ("Preview", "Guide"):
                return tell("preview", "Look up installed app " + name)
            reply = ask("installed", name)
            if reply.get("unmatched") is not True:
                if worker and worker.session:
                    worker.close()
                tell("launched", name)
                return
            if not (req.get("started") and vendor in ENDPOINTS and (req.get("live") or full)
                    and not req.get("localVoice")):
                raise ValueError("No matching app. Use its Start menu name.")
            # Unknown 'open' requests may refer to controls in the shared app.
            # Fall through the same target checks as any other new task.
            launch = intent = None
    if launch:
        if not switch:
            check(dict(op="open", text=name), (1, 1), mode)
        label = ("Switch to " if switch else "Open ") + name
        if url:
            label += " → " + url
        if mode in ("Preview", "Guide"):
            tell("preview", label + (" then " + follow if follow else ""))
            return
        handoff = (req.get("followApps") is True and req.get("spoken") is True
                       and app_key(name) in APPS and interactive)
        simple_chrome = (req.get("spoken") is True and app_key(name) == "chrome"
                         and not (url or switch) and (not follow or handoff))
        routine = user_command and (full or hands_free) and (
            (app_key(name) in APPS and (not url or app_key(name) in BROWSERS and routine_site(url)))
            or (not url and routine_site(name)))
        if not routine and (url or (req.get("live") and not simple_chrome) or
                            not (req.get("spoken") is True and app_key(name) in APPS)):
            ask("confirm", label, focus=False, launch=True)
        if not switch:
            pid = app_launch(name, True, url)
            tell("launched", name, chrome=simple_chrome and not handoff)
        if follow or switch or handoff:
            exe = APPS[app_key(name)][0][:-4]
            target = ask("switch", name, exe=exe, wait=not switch,
                         launchedPid=pid if not switch and isinstance(pid, int) else 0)
            if worker and worker.session:
                worker.bind(dict(req, hwnd=target["hwnd"], pid=target["pid"], started=target["started"]))
            if follow:
                transferred = handoff and target.get("live") is True
                run(
                    dict(
                        req,
                        text=follow,
                        hwnd=target["hwnd"],
                        pid=target["pid"],
                        started=target.get("started"),
                        app=exe,
                        pointer=target["pointer"],
                        addressReady=False,
                        live=transferred,
                        spoken=req.get("spoken") is True and (transferred or not req.get("live")),
                        history=[],
                        scroll=None,
                    ),
                    depth + 1,
                    worker=worker,
                )
        return
    window = Window(req)
    realtime = req.get("realtimeAction")
    if realtime is not None:
        if not (interactive and req.get("live") and req.get("spoken")
                and req.get("hwnd") and text == "Realtime action" and not intent):
            raise ValueError("No active realtime window.")
        realtime = json.loads(realtime)
        allowed = {"scroll", "point", "press", "click", "type"}
        if full or mode == "Drive":
            allowed.update(("move", "drag"))
        if not isinstance(realtime, dict) or realtime.get("op") not in allowed:
            raise ValueError("Unsupported realtime proposal.")
    if not window.handle and not (intent and mode in ("Preview", "Guide")):
        raise ValueError(
            "Hold Ctrl + Space inside the app you want to control, or select its window in Halodive."
        )
    if mode in ("Drive", "Background") and re.fullmatch(
        r"cmd|powershell(?:_ise)?|pwsh|windowsterminal|conhost|regedit|mmc|mintty|wsl|bash",
        req.get("app", ""),
        re.I,
    ):
        raise ValueError("Input into system consoles is disabled.")
    live = (interactive and req.get("spoken") is True and req.get("live") is True
            and (depth == 0 or req.get("followApps") is True))
    local_action = None
    lookup = (mode in ("Drive", "Guide", "Preview") and user_command and not intent and depth == 0
              and req.get("localPointer") is True and req.get("pid") and req.get("started"))
    if lookup:
        window.verify()
        local_action = ask("locate", "Finding visible control", width=window.size[0], height=window.size[1]).get("action")
        if local_action is not None:
            if not isinstance(local_action, dict) or local_action.get("op") not in ("click", "move"):
                raise ValueError("Invalid local control match.")
            window.verify()
    if not intent and local_action is None and vendor not in ENDPOINTS:
        raise ValueError(
            "Try “scroll down”, “open Notepad” or “press control+f”. For a screen question, pick a vision model in Settings."
        )
    # Drive owns one verified window and executes one proposal per fresh
    # frame. The native companion is specifically for background delivery.
    if not intent and local_action is None and realtime is None and mode == "Drive" and req.get("localVoice"):
        raise ValueError("Start Live view to use vision, or say ‘ask Halodive’ first.")
    if realtime is None and not intent and mode == "Background" and req.get("started") and (not live or should_stream_window_actions(req)):
        if req.get("localVoice"):
            raise ValueError("No local command matched. Say ‘ask Halodive’ first for AI, or start Live view.")
        window.verify()
        if worker is not None:
            worker.plan(req)
        else:
            temporary = VoiceWorker()
            try:
                temporary.plan(req)
            finally:
                temporary.close()
        return
    previous = []
    for step in range(8):
        if local_action is not None:
            action = local_action
        elif realtime is not None:
            window.verify()
            action = realtime
        elif intent:
            pointer = window.pointer(req["pointer"]) if window.handle else (640, 360)
            action = resolve_action(intent, *window.size, pointer)
        else:
            window.verify()
            frame = ask(
                "frame",
                "Reading selected window",
                width=window.size[0],
                height=window.size[1],
            )
            tell("status", "Thinking with " + ("OpenRouter + local Qwen" if live and vendor == "OpenRouter" else vendor))
            action = None
            if live and not previous and frame.get("proposal"):
                try:
                    candidate = json.loads(frame["proposal"])
                    check(candidate, window.size, mode, model=True)
                    action = candidate
                except (TypeError, ValueError):
                    pass
            if action is None:
                plan = req
                if live and not previous and frame.get("localLabels"):
                    plan = dict(req, localLabels=frame["localLabels"])
                if live and vendor == "OpenRouter":
                    plan = dict(plan, _report=lambda line: tell("status", line))
                if live and vendor == "ChatGPT" and worker and (worker.session or worker.prepared):
                    plan = dict(plan, _chatgpt_step=worker.chatgpt_step)
                action = next_step(plan, frame["image"], previous)
            window.verify()
        # Modifier chords cannot be posted into an inactive window. Ask the
        # user before bringing one explicitly requested shortcut to the front.
        direct_chord = (
            intent
            and intent.kind == "press"
            and mode == "Background"
            and len(intent.keys) > 1
        )
        address = None
        if (not literal and intent and intent.kind == "type" and req.get("spoken") and
                req.get("app", "").lower() in {"chrome", "msedge", "firefox", "brave", "opera"}
                and mode in ("Background", "Drive")):
            domain = re.sub(r"\s+dot\s+|\s*\.\s*", ".", intent.text.strip().rstrip(".!?"), flags=re.I)
            if re.fullmatch(r"(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}", domain, re.I):
                address = domain.lower()
                action["text"] = address
        chrome_enter = (intent and intent.kind == "press" and intent.keys == ("enter",)
                        and req.get("spoken") and req.get("app", "").lower() in {"chrome", "msedge", "firefox", "brave", "opera"}
                        and mode == "Background")
        realtime_drive = realtime is not None and full and (
            action["op"] in {"move","drag"} or
            action["op"] == "press" and len(read_chord(action.get("keys", "")) or ()) > 1)
        delivery_mode = "Drive" if direct_chord or address or chrome_enter or realtime_drive else mode
        action = check(action, window.size, delivery_mode, not intent and local_action is None)
        op, label = action["op"], describe(action)
        if lookup and req.get("pointerOp") in ("click", "move") and op != "done":
            # A miss can delegate finding the point, never the user's verb.
            if op != req["pointerOp"] or (op == "click" and (
                    action["button"] != req.get("pointerButton", "left")
                    or action["count"] != req.get("pointerCount", 1))):
                raise ValueError("The proposed action did not match the requested pointer action.")
        if address:
            label = "Focus the address bar and type “" + address + "” without pressing Enter"
        if direct_chord:
            label = (
                "Bring this window to the foreground for one Drive shortcut. " + label
            )
        if op == "done":
            tell("reply", label)
            return
        if op in ("point", "highlight", "arrow") or mode in ("Preview", "Guide"):
            if mode != "Preview" and "x" in action and window.handle:
                tell(
                    "point",
                    label,
                    x=window.origin[0] + action["x"],
                    y=window.origin[1] + action["y"],
                    shape="arrow" if op == "drag" else op,
                    x2=window.origin[0] + action.get("x2", action["x"]),
                    y2=window.origin[1] + action.get("y2", action["y"]),
                )
            else:
                tell("preview", label)
        else:
            if action in previous:
                raise ValueError("Stopped before repeating a previous action.")
            direct_scroll = (
                req.get("spoken") is True
                and mode == "Background"
                and intent is not None
                and op == "scroll"
            )
            if live and delivery_mode == "Background" and routine_navigation(action):
                ask("navigate", label, hwnd=req["hwnd"], pid=req["pid"], started=req["started"])
            elif live or not direct_scroll:
                app = req.get("app", "").lower()
                editor_text = (app == "notepad" and op == "type" and req.get("followApps") is True)
                browser_keys = (op == "press" and app in {"chrome", "msedge", "firefox", "brave", "opera"}
                                and action["keys"] in {"control+l", "control+f", "control+t", "control+tab",
                                                       "control+shift+tab", "alt+left", "alt+right",
                                                       "control+=", "control+-"})
                direct = (req.get("fastVoice") is True and req.get("spoken") is True and
                          mode == "Background" and intent is not None and
                          (address is not None or editor_text or browser_keys or
                           (chrome_enter and req.get("addressReady") is True)))
                nav = {}
                if (live and delivery_mode == "Background" and req.get("fastVoice") and op == "click" and
                        action["button"] == "left" and action["count"] == 1):
                    nav = dict(navX=window.origin[0] + action["x"], navY=window.origin[1] + action["y"])
                ask(
                    "direct" if direct else "confirm",
                    label,
                    focus=delivery_mode == "Drive",
                    addressBar=address is not None,
                    oneShot=bool(direct_chord),
                    **nav,
                )
            if address:
                window.deliver(dict(op="press", keys="control+l"), "Drive")
                import time
                time.sleep(0.06)
            window.deliver(action, delivery_mode)
            indicator = {}
            if "x" in action and "y" in action:
                indicator = dict(haloX=window.origin[0] + action.get("x2", action["x"]),
                                 haloY=window.origin[1] + action.get("y2", action["y"]))
            tell("step", label, address=address is not None, **indicator)
        if op == "scroll":
            tell("scroll", "", dy=action["dy"])
        if (
            intent or realtime is not None or local_action is not None
            or (lookup and op in ("click", "move"))
            or mode in ("Preview", "Guide")
            or op in ("point", "highlight", "arrow")
        ):
            return
        previous.append(action)
        # Live view waits for the shared window to change on the desktop.
        if not live and not (mode == "Drive" and req.get("adaptiveFrames")):
            import time
            time.sleep(0.65)
    raise ValueError("Stopped at the eight-step limit.")


if __name__ == "__main__":
    worker = VoiceWorker()
    try:
        while line := worker.read():
            if line == b"\n":
                # Preload the lazy imports while the microphone is listening.
                import agent  # noqa: F401
                import halodive.server  # noqa: F401
                continue
            request = json.loads(line)
            if "preparePlanner" in request:
                if set(request) == {"preparePlanner"}:
                    worker.prepare_planner(request["preparePlanner"])
                del request, line
                continue
            if "prepareAnswer" in request:
                worker.prepare_answer(request)
                del request, line
                continue
            worker.bind(request)
            run(request, worker=worker)
            reusable = bool(request.get("reuseWorker") and request.get("spoken"))
            del request, line
            tell("done", "Finished", reusable=reusable)
            if not reusable:
                break
    except (ValueError, OSError) as exc:
        tell("error", str(exc))
        sys.exit(1)
    except Exception as exc:
        tell("error", f"Could not complete the task ({type(exc).__name__}).")
        sys.exit(1)
    finally:
        worker.close()
