"""Windows voice shortcut grammar; all resulting chords still pass the gate."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))

import pytest

from grammar import interpret, resolve_action


@pytest.mark.parametrize(
    "phrase,keys",
    [
        ("select all", ("control", "a")),
        ("copy", ("control", "c")),
        ("cut that", ("control", "x")),
        ("paste", ("control", "v")),
        ("undo", ("control", "z")),
        ("redo", ("control", "y")),
        ("save", ("control", "s")),
        ("print", ("control", "p")),
        ("open a file", ("control", "o")),
    ],
)
def test_common_windows_editing_shortcuts(phrase, keys):
    intent = interpret(phrase, app="Notepad")
    assert intent is not None and intent.kind == "press" and intent.keys == keys
    assert resolve_action(intent, 1280, 720) == {"op": "press", "keys": "+".join(keys)}


@pytest.mark.parametrize(
    "phrase,app,keys",
    [
        ("focus the address bar", "chrome.exe", ("control", "l")),
        ("focus the location bar", "explorer.exe", ("control", "l")),
        ("focus the address bar", "explorer.exe", ("control", "l")),
        ("go up one folder", "explorer.exe", ("alt", "up")),
        ("show properties", "explorer.exe", ("alt", "enter")),
        ("show downloads", "chrome", ("control", "j")),
        ("show browser history", "msedge", ("control", "h")),
        ("reopen last closed tab", "firefox.exe", ("control", "shift", "t")),
        ("create a new folder", "File Explorer", ("control", "shift", "n")),
        ("rename", "Windows Explorer", ("f2",)),
        ("find", "Microsoft Edge", ("control", "f")),
        ("go back", "msedge.exe", ("alt", "left")),
        ("new tab", "Google Chrome", ("control", "t")),
    ],
)
def test_browser_and_explorer_shortcuts_use_windows_keys(phrase, app, keys):
    intent = interpret(phrase, app=app)
    assert intent is not None and intent.keys == keys


@pytest.mark.parametrize(
    "phrase,app",
    [
        ("focus the address bar", "Notepad"),
        ("show properties", "Notepad"),
        ("show downloads", "File Explorer"),
        ("focus the location bar", "Chrome"),
        ("create a new folder", "Chrome"),
        ("rename", "Notepad"),
        ("go back", "File Explorer"),
    ],
)
def test_context_specific_shortcuts_do_not_run_in_other_apps(phrase, app):
    assert interpret(phrase, app=app) is None


@pytest.mark.parametrize(
    "phrase",
    ["copy the link", "paste it into the address bar", "save this and close it", "rename the folder"],
)
def test_longer_tasks_remain_on_planner_path(phrase):
    assert interpret(phrase, app="File Explorer") is None


def test_file_explorer_launch_alias_is_already_supported():
    import launcher

    assert launcher.app_key("Windows Explorer") == "file explorer"
    assert launcher.app_key("File Explorer") in launcher.APPS


@pytest.mark.parametrize("phrase,app", [
    ("open a file", "Notepad"), ("open a new tab", "chrome"),
    ("open history", "msedge"), ("open properties", "explorer"),
    ("rename", "explorer"), ("go up one folder", "explorer"),
])
def test_shortcuts_take_precedence_over_app_lookup(phrase, app, monkeypatch):
    import dive

    events = []
    monkeypatch.setattr(dive, "tell", lambda kind, text, **kw: events.append((kind, text)))
    dive.run({"text": phrase, "mode": "Preview", "provider": "Offline", "app": app})
    assert len(events) == 1
    assert events[0][0] == "preview" and events[0][1].startswith("Press ")
