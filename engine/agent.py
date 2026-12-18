"""A desktop planner and its Windows client, bound to one shared window."""
import asyncio
from contextlib import AsyncExitStack
import json
import os
from pathlib import Path
import secrets
import subprocess
import tempfile


def live_scope(req):
    if not (req.get("reuseWorker") and req.get("live") and req.get("spoken")
            and (req.get("mode") == "Background" or
                 (req.get("mode") == "Drive" and req.get("autoPointer") is True))
            and req.get("hwnd") and req.get("started")
            and req.get("pid") and req.get("realtimeAction") is None):
        return None
    return tuple(req.get(k) for k in (
        "hwnd", "pid", "started", "app", "provider", "model", "endpoint",
        "language", "localVision", "fullCommand", "autoPointer",
    )) + (bool(req.get("key") or req.get("hasKey")),)


async def prepare_session(info):
    """Connect an idle private client. Only turn() can send text or start capture."""
    req = dict(info, live=True, spoken=True, reuseWorker=True, mode="Background")
    scope = live_scope(req)
    if scope is None or not req.get("app"):
        return None
    client = Path(__file__).with_name("halodive-windows.exe")
    vendor = req["provider"].lower().replace(" ", "")
    planner = DesktopSession(scope, None, lambda *_: None)
    try:
        async with asyncio.timeout(4):
            await planner.open(req, client, vendor)
            while not planner.connected():
                if planner.proc.returncode is not None:
                    raise RuntimeError("Private client exited during preparation")
                await asyncio.sleep(0.015)
        return planner
    except BaseException:
        await planner.close()
        raise


async def run_agent(req, ask, tell, *, client=None, session=None):
    vendor = req["provider"].lower().replace(" ", "")
    if vendor not in ("openrouter", "ollama", "lmstudio", "anthropic", "gemini", "openai",
                      "vllm", "openai-compatible", "chatgpt"):
        raise ValueError("Choose a vision provider in Settings.")
    if vendor not in ("ollama", "lmstudio", "vllm", "openai-compatible", "chatgpt") and not req.get("key"):
        raise ValueError("Add your provider key in Settings.")
    app = req["app"]
    if not app or not req["pid"] or not req.get("started"):
        raise ValueError("Select a running app for Background automation.")
    client = client or Path(__file__).with_name("halodive-windows.exe")
    if not client.is_file():
        raise ValueError("The native Windows client is missing. Rebuild Halodive.")
    if req.get("live") and req.get("spoken") and req.get("hwnd"):
        # WPF validates the live session and the window instance on every turn.
        ask("stream", "Starting live actions", hwnd=req["hwnd"], pid=req["pid"], started=req["started"])
    else:
        ask("agent", f"Share all visible windows and UI text of this {app} process, your request "
            f"and recent exchanges with {req['provider']}? The assistant can act inside this app "
            "until the task ends. Sensitive steps require confirmation. Press Esc twice to stop.")

    scope = live_scope(req)
    if session is not None and (scope is None or scope != session.scope or not session.connected()):
        await session.close()
        session = None
    planner = session or DesktopSession(scope, ask, tell)
    planner.ask, planner.tell = ask, tell
    try:
        if session is None:
            await planner.open(req, client, vendor)
        await planner.turn(req)
    except BaseException:
        await planner.close()
        raise
    if scope is not None:
        return planner
    await planner.close()
    return None


class DesktopSession:
    def __init__(self, scope, ask, tell):
        self.scope = scope
        self.ask = ask
        self.tell = tell
        self.cleanup = AsyncExitStack()
        self.replies = []
        self.errors = []
        self.task_id = None

    def connected(self):
        return self.proc.returncode is None and len(self.hub.sessions) == 1

    def notify(self, kind, data):
        if kind == "error":
            self.errors.append(str(data.get("message", "Planner failed"))[:500])
        elif kind == "say":
            self.replies.append(data["text"])
            self.tell("reply", data["text"])
        elif kind == "task.updated":
            if data.get("state") == "active" and data.get("origin") == "user":
                self.task_id = data["task_id"]
            if data.get("state") == "done" and data["task_id"] == self.task_id and data.get("notes"):
                note = data["notes"][-1]
                if note and note != "done" and note not in self.replies:
                    self.replies.append(note)
                    self.tell("reply", note)
        elif kind == "computer.label.updated":
            self.tell("status", data["label"])

    async def confirm(self, summary):
        result = await asyncio.to_thread(self.ask, "confirm", summary, focus=False)
        return result.get("ok") is True

    async def open(self, req, client, vendor):
        # Import the planner only after WPF has approved this target.
        from websockets.asyncio.server import serve
        from halodive.config import Config
        from halodive.server import Hub

        folder = self.cleanup.enter_context(tempfile.TemporaryDirectory(prefix="halodive-", ignore_cleanup_errors=True))
        model = req["model"]
        if vendor == "chatgpt" and model == "default":
            model = ""
        cfg = Config(provider=vendor + ":" + model, decider="local", data_dir=folder)
        if vendor in ("vllm", "openai-compatible"):
            from planner import compatible_base
            cfg.base_urls[vendor] = compatible_base(req.get("endpoint"))
            os.environ.pop("HALODIVE_" + vendor.upper().replace("-", "_") + "_BASE_URL", None)
        cfg.stt_language = req.get("language", "en")
        cfg.desktop_live = bool(req.get("live") and req.get("spoken"))
        if vendor == "openrouter" and cfg.desktop_live:
            import router_limit
            cfg.router_limit = router_limit
        cfg.desktop_vision = req.get("localVision")
        cfg.key_envs = {}
        if (req.get("key") or req.get("hasKey")) and vendor not in ("ollama", "lmstudio", "chatgpt"):
            cfg.key_envs = {vendor: ["HALODIVE_TASK_CREDENTIAL"]}
        self.hub = Hub(cfg)
        self.hub.desktop = (self.notify, self.confirm, self.memory(req))

        token = secrets.token_urlsafe(32)
        accepted = False

        async def accept(ws):
            nonlocal accepted
            if accepted or ws.request.headers.get_all("x-halodive-session") != [token]:
                await ws.close(1008, "Access denied")
                return
            accepted = True
            # Only the original client can use this session. Close the listener
            # as soon as it connects, keeping the accepted socket alive.
            server.close(close_connections=False)
            await self.hub.websocket(ws)

        if vendor == "chatgpt":
            from halodive.providers.chatgpt import close_all
            self.cleanup.push_async_callback(close_all)
        elif self.scope is not None:
            # Give the user time to speak the follow-up. Creating a pool
            # does not send a request, and providers may close idle sockets.
            from halodive.providers import _http
            _http.client(cfg.base_url(vendor), live=True)
        server = await self.cleanup.enter_async_context(
            serve(accept, "127.0.0.1", 0, origins=[None], max_size=8 << 20,
                  ping_interval=None, close_timeout=1))
        port = server.sockets[0].getsockname()[1]
        env = {k: v for k, v in os.environ.items() if k.upper() in
               {"SYSTEMROOT", "WINDIR", "PATH", "TEMP", "TMP", "LOCALAPPDATA", "USERPROFILE"}}
        env.update(HALODIVE_SESSION_TOKEN=token, HALODIVE_TARGET=f"{req['pid']}:{req['started']}")
        if cfg.desktop_live and req.get("hwnd"):
            env["HALODIVE_WINDOW"] = str(int(req["hwnd"]))
        if self.scope is not None:
            env["HALODIVE_LIVE_PIPE"] = "1"
            # Only a desktop-created Live view with a verified window can
            # delegate pointer delivery. A model cannot set the client mode.
            if req.get("autoPointer") is True:
                env["HALODIVE_AUTO_POINTER"] = "1"
        else:
            env["HALODIVE_TASK"] = req["text"]
        self.tell("status", "Starting Windows UI Automation…")
        self.proc = await asyncio.create_subprocess_exec(
            str(client), "--brain", f"ws://127.0.0.1:{port}/v1/session",
            "--private", req["app"], "--mode", "background", "--seconds", "170",
            stdin=subprocess.PIPE if self.scope is not None else subprocess.DEVNULL,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env, creationflags=subprocess.CREATE_NO_WINDOW)
        self.cleanup.push_async_callback(self.stop_client)

    @staticmethod
    def memory(req):
        return "\n".join(req.get("history", []))[-2000:]

    async def stop_client(self):
        if self.proc.stdin:
            self.proc.stdin.close()
        if self.proc.returncode is None:
            try:
                self.proc.kill()
            except ProcessLookupError:
                pass
        await self.proc.wait()

    async def close(self):
        await self.cleanup.aclose()

    async def turn(self, req):
        self.replies.clear()
        self.errors.clear()
        self.task_id = None
        if self.hub.sessions:
            session, = self.hub.sessions
            session.memory = self.memory(req)
            self.tell("status", "Continuing in " + req["app"])
        try:
            if self.hub.cfg.key_envs:
                os.environ["HALODIVE_TASK_CREDENTIAL"] = req["key"]
            async with asyncio.timeout(185):
                if self.scope is None:
                    out, err = await self.proc.communicate()
                    if b"stopped: Esc" in out:
                        raise ValueError("Stopped by user.")
                    success = self.proc.returncode == 0
                else:
                    # Never retry after writing a request. Some actions may
                    # already have run by the time a disconnect is detected.
                    self.proc.stdin.write(json.dumps(req["text"]).encode() + b"\n")
                    await self.proc.stdin.drain()
                    success = (await self.proc.stdout.readline()).rstrip(b"\r\n") == b"done"
                    err = b"" if success else await self.proc.stderr.read()
                if self.errors:
                    message = self.errors[-1]
                    raise ValueError(message.replace(req["key"], "[redacted]") if req.get("key") else message)
                if not success:
                    lines = err.decode("utf8", "replace").strip().splitlines()
                    raise ValueError(lines[-1][:500] if lines else "Windows client stopped.")
                if self.scope is not None:
                    if not self.connected():
                        raise ValueError("Live planner disconnected.")
                    session, = self.hub.sessions
                    await session.finish_desktop_turn()
                    self.hub.desktop = (self.notify, self.confirm, "")
                if not self.replies:
                    self.tell("reply", "Windows task completed.")
        except TimeoutError:
            raise ValueError("Windows task timed out.") from None
        finally:
            os.environ.pop("HALODIVE_TASK_CREDENTIAL", None)
