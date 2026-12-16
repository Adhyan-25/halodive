"""One isolated task. The desktop answers frame and confirmation requests by pipe."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import json
import re

from grammar import interpret, read_chord, resolve_action
from launcher import APPS, BROWSERS, app_key, app_launch, launch_request, public_navigation
from planner import ENDPOINTS, next_step
from windows import Window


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


def run(req, depth=0):
    mode, vendor, text = req["mode"], req["provider"], req["text"].strip()
    if (
        mode not in ("Preview", "Guide", "Background", "Drive")
        or not text
        or len(text) > 4000
    ):
        raise ValueError("Invalid task.")
    if (
        depth == 0
        and mode == "Background"
        and ((req.get("spoken") is False and req.get("explicitBrowserTarget") is True)
             or (req.get("spoken") is True and req.get("spokenBrowserTarget") is True))
        and not req.get("live")
        and all(req.get(field) for field in ("hwnd", "pid", "started"))
    ):
        browser = req.get("app", "").lower()
        browser = "edge" if browser == "msedge" else browser
        url = public_navigation(text, spoken=req.get("spoken") is True)
        if browser in BROWSERS and url:
            app_launch(browser, True, url)
            tell("launched", f"Opened {url} in {browser.title()}.", preserveTarget=True)
            return
    intent = interpret(
        text, app=req.get("app"), last_scroll=req.get("scroll"), now=req.get("now")
    )
    # Launch commands aren't input into a previously selected window.
    launch = launch_request(text)
    if launch or (intent and intent.kind == "open"):
        if depth >= 4:
            raise ValueError("Stopped at the four-app limit.")
        name, url, follow, switch = launch or (intent.text, None, "", False)
        if not switch:
            check(dict(op="open", text=name), (1, 1), mode)
        label = ("Switch to " if switch else "Open ") + name
        if url:
            label += " → " + url
        if mode in ("Preview", "Guide"):
            tell("preview", label + (" then " + follow if follow else ""))
            return
        if url or not (req.get("spoken") is True and app_key(name) in APPS):
            ask("confirm", label, focus=False, launch=True)
        if not switch:
            app_launch(name, True, url)
            tell("launched", name)
        if follow or switch:
            exe = APPS[app_key(name)][0][:-4]
            target = ask("switch", name, exe=exe, wait=not switch)
            if follow:
                run(
                    dict(
                        req,
                        text=follow,
                        hwnd=target["hwnd"],
                        pid=target["pid"],
                        app=exe,
                        pointer=target["pointer"],
                        history=[],
                        scroll=None,
                    ),
                    depth + 1,
                )
        return
    window = Window(req)
    if not intent and vendor not in ENDPOINTS:
        raise ValueError(
            "Try “scroll down”, “open Notepad” or “press control+f”. For a screen question, pick a vision model in Settings."
        )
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
    previous = []
    for step in range(8):
        if intent:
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
            tell("status", "Thinking with " + vendor)
            action = next_step(req, frame["image"], previous)
            window.verify()
        # Modifier chords cannot be posted into an inactive window. Ask the
        # user before bringing one explicitly requested shortcut to the front.
        direct_chord = (
            intent
            and intent.kind == "press"
            and mode == "Background"
            and len(intent.keys) > 1
        )
        delivery_mode = "Drive" if direct_chord else mode
        action = check(action, window.size, delivery_mode, not intent)
        op, label = action["op"], describe(action)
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
            if not direct_scroll:
                ask(
                    "confirm",
                    label,
                    focus=delivery_mode == "Drive",
                    oneShot=bool(direct_chord),
                )
            window.deliver(action, delivery_mode)
            tell("step", label)
        if op == "scroll":
            tell("scroll", "", dy=action["dy"])
        if (
            intent
            or mode in ("Preview", "Guide")
            or op in ("point", "highlight", "arrow")
        ):
            return
        previous.append(action)
        import time

        time.sleep(0.65)
    raise ValueError("Stopped at the eight-step limit.")


if __name__ == "__main__":
    try:
        run(json.loads(sys.stdin.buffer.readline()))
        tell("done", "Finished")
    except (ValueError, OSError) as exc:
        tell("error", str(exc))
        sys.exit(1)
    except Exception as exc:
        tell("error", f"Could not complete the task ({type(exc).__name__}).")
        sys.exit(1)
