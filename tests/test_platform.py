"""`platform` in session.create: the planner, the safety gate and instant
commands use ctrl shortcuts for Windows and Linux clients, cmd for macOS."""

import asyncio
import json
from types import SimpleNamespace

import pytest

from brain_host import as_brain_host
from ws_test_server import socket_dir, ws_connection

from halodive import instant, platforms
from halodive.brain.prompt import SYSTEM_PROMPT, GUIDE_PROMPT, system_prompt
from halodive.commands import parse_line
from halodive.config import Config
from halodive.safety.gate import SafetyGate
from halodive.server import Hub
from halodive.server.dispatch import WireGate
from halodive.server.session import PLATFORMS, Session
from test_server import frame, send, until


@pytest.mark.parametrize("platform", ["windows"])
def test_pc_prompts_use_ctrl_shortcuts(platform):
    p = system_prompt(platform=platform)
    assert f"operates a {platform.capitalize()} computer" in p
    for mac in ("cmd+l", "cmd+t", "cmd+space", "cmd+tab", "cmd+shift+t", "cmd+o", "cmd+shift+/", "macOS"):
        assert mac not in p, mac
    for pc in ("ctrl+l", "ctrl+t", "alt+tab", "ctrl+shift+t", "ctrl+o", "ctrl is the shortcut key"):
        assert pc in p, pc
    # Other parts of the prompt are unchanged.
    assert "Never send, delete, buy, post or submit" in p
    guide = system_prompt(platform=platform, guide=True)
    assert "their Mac" not in guide and "computer" in guide


def test_session_create_reads_the_platform(monkeypatch):
    async def create(**extra):
        s = Session(Config(provider="fake", decider="fake"))
        try:
            await s.create({"mode": "dry-run", "modes": ["dry-run"], **extra})
            return s.platform, s.brain().cfg.platform, WireGate(s, None)
        finally:
            s.tasks.close()

    # A Windows client talks to a brain on its own Windows machine.
    as_brain_host(monkeypatch, "windows")
    platform, planner, gate = asyncio.run(create(platform="windows"))
    assert (platform, planner, gate.platform) == ("windows", "windows", "windows")
    assert {"shift", "forwarddelete"} in gate.confirm_combos
    # No platform named (older clients): the brain's own OS, here a Mac.
    as_brain_host(monkeypatch, "windows")
    platform, planner, gate = asyncio.run(create())
    assert (platform, planner, gate.platform) == (None, None, "windows"), "absent: the brain's own OS"
    assert {"shift", "forwarddelete"} in gate.confirm_combos
    with pytest.raises(ValueError):
        asyncio.run(create(platform="beos"))
    with pytest.raises(ValueError):
        asyncio.run(create(platform=["windows"]))
    assert PLATFORMS == ("windows",)


def test_gate_uses_the_clients_platform_not_the_brains(monkeypatch):
    # Each gate runs in a brain on its client's own OS (a client only talks to
    # a brain on its own machine, tests/brain_host.py).
    as_brain_host(monkeypatch, "windows")
    win = SafetyGate(platform="windows")
    # Deleting and closing ask by rule; locking and Run do not.
    assert win.rule_check(parse_line("press shift+del")).action == "confirm"
    assert win.rule_check(parse_line("press alt+f4")).action == "confirm"
    for line in ("press win+r", "press win+l"):
        assert win.rule_check(parse_line(line)) is None, line
    # cmd+backspace is {cmd, delete}; a Windows brain reads the word "delete"
    # as forward delete (act/keys.py normalize_key).
    assert win.rule_check(parse_line("press cmd+backspace")).action == "confirm", "macOS rules still hold"
    # A Windows client's typed text goes through the Windows shell deny rules.
    assert win.rule_check(parse_line('type "del /f /s /q *"')).action == "deny"
    # Navigation shortcuts skip the risk check on their own platform only.
    assert not win.needs_risk_check(parse_line("press ctrl+l"))
    assert win.needs_risk_check(parse_line("press cmd+l")), "Win+L is not a navigation shortcut"

    with pytest.raises(ValueError):
        SafetyGate(platform="os2")


def test_instant_zoom_uses_ctrl_off_macos():
    assert instant.match("zoom in", platform="windows").keys == ("control", "=")
    assert instant.match("zoom out", platform="windows").keys == ("control", "-")
    assert instant.match("next tab", platform="windows").keys == ("control", "tab")


def test_a_windows_session_plans_ctrl_end_to_end(monkeypatch):
    as_brain_host(monkeypatch, "windows")

    async def run():
        hub = Hub(Config(provider="fake", decider="fake", stt="fake:search"))
        with socket_dir() as tmp:
            async with ws_connection(hub.websocket, tmp + "/ws") as ws:
                await send(ws, "session.create", mode="dry-run", modes=["dry-run"], platform="windows")
                await until(ws, "session.created", brain="halodive/0.2")
                await ws.send(frame())
                await send(ws, "media.frame.meta", seq=17, display=1)
                s = next(iter(hub.sessions))
                await s.ring.wait_first()
                await send(ws, "input.text.append", text="zoom in")
                async with asyncio.timeout(5):
                    while True:
                        event = json.loads(await ws.recv())
                        if event["type"] == "computer.commands":
                            return [c["line"] for c in event["data"]["cmds"]]

    lines = asyncio.run(run())
    assert lines == ["press control+="], lines
