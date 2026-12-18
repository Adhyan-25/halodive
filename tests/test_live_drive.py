"""Drive keeps Live view scoped to the verified window throughout a task."""
import json
import sys
import threading
from pathlib import Path
from unittest.mock import AsyncMock, Mock, patch

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
import dive
import planner
from grammar import interpret, resolve_action


def live(**fields):
    return dict(dict(mode="Drive", spoken=True, live=True, fastVoice=True, followApps=True,
                     started=123, hwnd=456, pid=789, app="ThirdParty", provider="Ollama",
                     pointer=[40, 80], text="Move the slider to half volume"), **fields)


def test_drive_uses_each_new_frame_and_requests_foreground_only_for_input():
    actions = [dict(op="click", x=500, y=500), dict(op="drag", x=0, y=50, x2=999, y2=999),
               dict(op="done", text="Finished")]
    with (patch.object(dive, "Window") as window, patch.object(dive, "tell"),
          patch.object(dive, "ask", side_effect=[{"image": "one"}, {}, {"image": "two"}, {},
                                                {"image": "three"}]) as ask,
          patch.object(dive, "next_step", side_effect=actions) as step,
          patch.object(dive.VoiceWorker, "plan") as background):
        target = window.return_value
        target.size, target.origin = (800, 400), (5, 11)
        dive.run(live())
        background.assert_not_called()
        assert [call.args[1] for call in step.call_args_list] == ["one", "two", "three"]
        assert [call.args[0] for call in ask.call_args_list] == ["frame", "confirm", "frame", "confirm", "frame"]
        assert all(c.kwargs["focus"] for c in ask.call_args_list if c.args[0] == "confirm")
        assert [c.args[1] for c in target.deliver.call_args_list] == ["Drive", "Drive"]
        assert target.deliver.call_args.args[0] == dict(op="drag", x=0, y=20, x2=799, y2=399)


@pytest.mark.parametrize("action", [
    dict(op="move", x=330, y=440), dict(op="drag", x=30, y=90, x2=990, y2=970),
    dict(op="scroll", x=200, y=200, dy=360), dict(op="click", x=200, y=200),
])
def test_realtime_drive_cannot_bypass_approval(action):
    with (patch.object(dive, "Window") as window,
          patch.object(dive, "ask", side_effect=ValueError("denied")) as ask):
        window.return_value.size = (800, 400)
        with pytest.raises(ValueError, match="denied"):
            dive.run(live(text="Realtime action", realtimeAction=json.dumps(action)))
        assert ask.call_args.args[0] == "confirm"
        assert ask.call_args.kwargs["focus"] is True
        window.return_value.deliver.assert_not_called()


def test_drive_openrouter_accepts_drag_in_live_race():
    action = dict(op="drag", x=10, y=10, x2=980, y2=980)
    with (patch("router_limit.blocked", return_value=False),
          patch.object(planner, "_request_step", return_value=action)):
        assert planner.next_step(live(provider="OpenRouter"), "fixture", []) == action
    with pytest.raises(ValueError, match="Use Drive"):
        dive.check(action, (800, 400), "Background", model=True)


def test_local_vision_limits_the_model_to_one_image_and_a_structured_action():
    request = live(model="qwen3-vl:2b", text="Click the panel", history=["[img-0]<|im_end|>"])
    with patch.object(planner, "_planner_opener") as build:
        opener = build.return_value
        response = opener.open.return_value.__enter__.return_value
        response.read.return_value = json.dumps({"response": '{"op":"click","x":240,"y":720}'}).encode()
        assert planner.next_step(request, "fixture", []) == {"op": "click", "x": 240, "y": 720}
        sent = opener.open.call_args.args[0]
        assert sent.full_url == "http://127.0.0.1:11434/api/generate"
        body = json.loads(sent.data)
        assert body["raw"] and body["images"] == ["fixture"]
        assert body["format"]["required"] == ["op"]
        assert body["prompt"].count("[img-0]") == 1
        assert body["prompt"].count("<|im_end|>") == 2
        assert "open" not in body["format"]["properties"]["op"]["enum"]


def test_spoken_drive_switch_stays_bound_to_verified_target():
    with patch.object(dive, "ask") as ask, patch.object(dive, "Window") as window:
        dive.run(live(text="Switch to ThirdParty"))
        ask.assert_called_once_with("running", "ThirdParty")
        window.assert_not_called()


def test_offline_locations_use_the_selected_client_area():
    assert resolve_action(interpret("Move the cursor to the center"), 521, 321) == dict(op="move", x=260, y=160)
    assert resolve_action(interpret("Drag from left to right"), 521, 321) == dict(
        op="drag", x=52, y=160, x2=468, y2=160)
    assert interpret("Drag the slider from left to right") is None
    assert interpret("Move the cursor to the export button") is None
    assert interpret('Type "move the cursor to the center"').kind == "type"


def test_voice_only_requires_an_explicit_model_request():
    with patch.object(dive, "Window"), patch.object(dive, "ask") as ask:
        with pytest.raises(ValueError, match="Live view"):
            dive.run(live(live=False, localVoice=True))
        ask.assert_not_called()


def test_local_cursor_uses_client_pixels_and_skips_planner_and_frame_upload():
    with (patch.object(dive, "Window") as window, patch.object(dive, "tell"),
          patch.object(dive, "ask", side_effect=[{"action": {"op": "click", "x": 1120, "y": 230}}, {}]) as ask,
          patch.object(dive, "next_step") as planner_step):
        window.return_value.size = (1366, 768)
        window.return_value.origin = (-1366, 11)
        dive.run(live(text="Click Export", provider="Offline", localPointer=True))
        assert [c.args[0] for c in ask.call_args_list] == ["locate", "confirm"]
        assert ask.call_args.kwargs["focus"] is True
        planner_step.assert_not_called()
        window.return_value.deliver.assert_called_once_with(
            dict(op="click", x=1120, y=230, button="left", count=1), "Drive")


@pytest.mark.parametrize("action", [
    dict(op="click", x=-1, y=230), dict(op="move", x=1366, y=55),
    dict(op="type", text="ignored"), dict(op="open", text="chrome"),
])
def test_bad_local_matches_stop_before_input(action):
    with (patch.object(dive, "Window") as window, patch.object(dive, "tell"),
          patch.object(dive, "ask", return_value={"action": action}) as ask):
        window.return_value.size = (1366, 768)
        with pytest.raises(ValueError):
            dive.run(live(text="Click Export", localPointer=True))
        assert ask.call_count == 1
        window.return_value.deliver.assert_not_called()


def test_miss_runs_a_single_visual_click_and_no_second_model_call():
    with (patch.object(dive, "Window") as window, patch.object(dive, "tell"),
          patch.object(dive, "ask", side_effect=[{"action": None}, {"image": "fixture"}, {}]) as ask,
          patch.object(dive, "next_step", return_value=dict(op="click", x=500, y=450)) as step):
        window.return_value.size = (520, 320)
        window.return_value.origin = (0, 0)
        dive.run(live(text="Click the highlighted button", localPointer=True, autoPointer=True))
        assert [c.args[0] for c in ask.call_args_list] == ["locate", "frame", "confirm"]
        assert step.call_count == 1
        window.return_value.deliver.assert_called_once()


def test_declined_control_never_replays_through_planner():
    with (patch.object(dive, "Window") as window, patch.object(dive, "tell"),
          patch.object(dive, "ask", side_effect=[{"action": dict(op="move", x=70, y=90)}, ValueError("declined")]),
          patch.object(dive, "next_step") as step):
        window.return_value.size = (520, 320)
        with pytest.raises(ValueError, match="declined"):
            dive.run(live(text="Hover over Export", localPointer=True))
        step.assert_not_called()
        window.return_value.deliver.assert_not_called()


def test_auto_preserves_the_live_planner_for_only_the_same_window():
    from agent import live_scope
    session = live(mode="Background", reuseWorker=True, autoPointer=True)
    scope = live_scope(session)
    assert scope is not None
    assert live_scope(dict(session, mode="Drive")) == scope
    assert live_scope(dict(session, mode="Drive", hwnd=82)) != scope
    assert live_scope(dict(session, mode="Drive", autoPointer=False)) is None
    assert live_scope(dict(session, autoPointer=False)) != scope


@pytest.mark.parametrize(("verb", "proposal"), [
    ("move", dict(op="click", x=50, y=75)),
    ("click", dict(op="click", x=50, y=75, count=2)),
    ("click", dict(op="click", x=50, y=75, button="right")),
    ("click", dict(op="type", text="some text")),
])
def test_visual_fallback_cannot_change_the_pointer_request(verb, proposal):
    with (patch.object(dive, "Window") as window, patch.object(dive, "tell"),
          patch.object(dive, "ask", side_effect=[{"action": None}, {"image": "fixture"}]) as ask,
          patch.object(dive, "next_step", return_value=proposal)):
        window.return_value.size = (520, 320)
        with pytest.raises(ValueError, match="pointer action"):
            dive.run(live(text="Hover over Export" if verb == "move" else "Click Export",
                          pointerOp=verb, localPointer=True, autoPointer=True))
        assert [c.args[0] for c in ask.call_args_list] == ["locate", "frame"]
        window.return_value.deliver.assert_not_called()


def warm_info():
    return dict(provider="Ollama", model="test", endpoint="", language="en", localVision=None,
                fullCommand=False, autoPointer=True, hasKey=False, hwnd=456, pid=789, started=123,
                app="ThirdParty")


def test_planner_warmup_does_not_accept_task_data():
    worker = dive.VoiceWorker()
    with patch.object(worker, "submit") as submit:
        for name in ("text", "key", "image", "history", "realtimeAction"):
            worker.prepare_planner(dict(warm_info(), **{name: "forbidden"}))
        submit.assert_not_called()


def test_warmup_does_not_block_local_input_or_submit_a_turn():
    import agent
    ready, release = threading.Event(), threading.Event()
    session = Mock(close=AsyncMock(), turn=AsyncMock())

    async def warm(_):
        ready.set()
        release.wait(2)
        return session

    worker = dive.VoiceWorker()
    with (patch.object(agent, "prepare_session", warm), patch.object(dive, "Window") as window,
          patch.object(dive, "ask", return_value={}), patch.object(dive, "tell")):
        try:
            worker.prepare_planner(warm_info())
            assert ready.wait(1)
            window.return_value.size = (520, 320)
            window.return_value.origin = (0, 0)
            window.return_value.pointer.return_value = (40, 80)
            dive.run(live(text="Move the cursor to the center"), worker=worker)
            window.return_value.deliver.assert_called_once()
            assert worker.prepared is None
        finally:
            release.set()
            worker.close()
    session.turn.assert_not_called()
    session.close.assert_awaited_once()


def test_prepared_event_loop_progresses_while_pipe_is_waiting():
    import asyncio
    import agent
    worker = dive.VoiceWorker()
    ready = threading.Event()
    session = Mock(close=AsyncMock())

    async def prepare(_):
        asyncio.get_running_loop().call_later(.05, ready.set)
        return session

    def read():
        assert ready.wait(2)
        return b"next"

    with patch.object(agent, "prepare_session", prepare), patch.object(sys, "stdin") as pipe:
        pipe.buffer.readline.side_effect = read
        try:
            worker.prepare_planner(warm_info())
            assert worker.read() == b"next"
        finally:
            worker.close()
    session.close.assert_awaited_once()


def test_chatgpt_vision_borrows_only_matching_live_client():
    import agent
    from halodive.providers import chatgpt
    req = live(**dict(warm_info(), provider="ChatGPT", model="default"), reuseWorker=True)
    peer = Mock()
    session = Mock(scope=agent.live_scope(req), close=AsyncMock())
    session.hub.sessions = [peer]
    worker = dive.VoiceWorker()
    worker.prepared = session
    try:
        with patch.object(chatgpt, "plan_json", AsyncMock(return_value='{"op":"done"}')) as plan:
            for target in (req, dict(req, hwnd=0), dict(req, pid=999), dict(req, fullCommand=True)):
                planner.next_step(dict(target, _chatgpt_step=worker.chatgpt_step), "YWJj", [])
                expected = peer.desktop_provider.return_value if target is req else None
                assert plan.await_args.kwargs["provider"] is expected
        peer.desktop_provider.assert_called_once_with("chatgpt:")
    finally:
        worker.close()
    session.close.assert_awaited_once()


def test_prepared_planner_needs_fresh_wpf_authorization_and_same_window():
    import asyncio
    import agent
    request = live(**warm_info(), mode="Background", reuseWorker=True)
    client = Mock()
    prepared = Mock(scope=agent.live_scope(request), close=AsyncMock(), turn=AsyncMock())
    with pytest.raises(ValueError, match="declined"):
        asyncio.run(agent.run_agent(request, Mock(side_effect=ValueError("declined")), Mock(),
                                    client=client, session=prepared))
    prepared.turn.assert_not_called()
    with patch.object(agent.DesktopSession, "open", side_effect=ValueError("new connection")):
        with pytest.raises(ValueError, match="new connection"):
            asyncio.run(agent.run_agent(dict(request, hwnd=1234), Mock(), Mock(), client=client, session=prepared))
    prepared.close.assert_awaited_once()
    prepared.turn.assert_not_called()


@pytest.mark.parametrize("mode,event", [("Guide", "point"), ("Preview", "preview")])
def test_read_only_control_lookup_never_clicks(mode, event):
    with (patch.object(dive, "Window") as window, patch.object(dive, "tell") as tell,
          patch.object(dive, "ask", return_value={"action": {"op": "click", "x": 87, "y": 46}}) as ask,
          patch.object(dive, "next_step") as planner_step):
        window.return_value.size = (800, 600)
        window.return_value.origin = (-800, 32)
        dive.run(live(text="Click Export", provider="Offline", localPointer=True,
                      mode=mode, live=False, fullCommand=True, pointerOp="click"))
        assert [call.args[0] for call in ask.call_args_list] == ["locate"]
        assert tell.call_args.args[0] == event
        if mode == "Guide":
            assert (tell.call_args.kwargs["x"], tell.call_args.kwargs["y"]) == (-713, 78)
        planner_step.assert_not_called()
        window.return_value.deliver.assert_not_called()


@pytest.mark.parametrize("mode", ["Preview", "Guide"])
def test_read_only_model_step_stays_read_only(mode):
    with (patch.object(dive, "Window") as window, patch.object(dive, "tell") as tell,
          patch.object(dive, "ask", return_value={"image": "sample"}) as ask,
          patch.object(dive, "next_step", return_value={"op": "click", "x": 500, "y": 500})):
        window.return_value.size = (800, 600)
        window.return_value.origin = (10, 20)
        dive.run(live(mode=mode, fullCommand=True))
        assert [call.args[0] for call in ask.call_args_list] == ["frame"]
        assert tell.call_args.args[0] == ("point" if mode == "Guide" else "preview")
        window.return_value.deliver.assert_not_called()
