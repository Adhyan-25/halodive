# Halodive CLI on Windows

Keep `halodive.cmd` and `halodive-cli.ps1` beside `Halodive.exe`. From the
extracted package folder in PowerShell, try these local commands.

~~~powershell
.\halodive.cmd --version
.\halodive.cmd run --help
.\halodive.cmd mcp --help
.\halodive.cmd speech-model status
~~~

The wrapper extracts the embedded runtime to `%LOCALAPPDATA%\Halodive`.
Desktop settings and CLI provider configuration are separate. Store credentials
outside the checkout. Never paste keys into command arguments, issue reports or logs.

## Commands

- `run --provider fake:demo --text "hello"` captures a display and previews a scripted plan. The CLI defaults to dry run. Adding `--live` allows real input.
- `bench -n 1` measures local capture and JPEG encoding. Adding a provider can send a model request.
- `replay` reads local timing logs. Use `--runs-dir` to choose where a run logs events.
- `serve --host 127.0.0.1 --port 8765` runs the WebSocket planner until Ctrl+C.
- `mcp` exposes the MCP server over standard input and output. Connect only clients you trust.
- `run --voice-file request.wav` accepts a 16-bit WAV. For local whisper.cpp, run `install-voice.ps1` and use `--stt whisper-cpp`. Choose a language using `--stt-language en`.

## Optional CLI speech packages

The desktop uses Windows audio and can use the separate Whisper download.
The packaged CLI omits the optional microphone and ONNX extras. To use these
with a source checkout, install into an isolated Python 3.13 environment.

~~~powershell
py -3.13 -m venv .venv
.\.venv\Scripts\python.exe -m pip install ".[voice,local-stt]"
.\.venv\Scripts\halodive.exe speech-model --help
~~~

Model weights are separate downloads. A cloud provider may receive screen
content even in dry run. Check the provider and target before starting.
