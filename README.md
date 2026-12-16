# Halodive

A Windows x64 assistant for spoken or typed tasks. Start with local commands or choose a vision model to work with one window at a time.

[Download the Windows preview](https://github.com/Adhyan-25/halodive/releases/latest/download/Halodive.exe)

![Halodive in Background mode](desktop/preview.png)

## First run

1. Open Halodive.exe on Windows 10 or 11 x64 with .NET Framework 4.8. The preview is unsigned. It unpacks its embedded Python runtime under %LOCALAPPDATA%\Halodive.
2. Pick **Scroll down** and select **Preview**. With no window selected this uses a sample 1280 × 720 area. No key or network is needed.
3. Select an open window, then choose **Background** or **Drive** for real input. Try “type hello” in a blank document. Review each confirmation. Refresh the list if you just opened the app.
4. With **Background** and **Auto** selected, put the pointer over a scrollable page in the active app, hold **Ctrl + Space**, say “scroll down” and pause briefly. Halodive starts recognition after about 320 ms of quiet. You can keep holding the keys while it scrolls. Releasing early also submits the audio. Each hold runs at most one request. You can also pick a specific window and hold the microphone button. A selected window takes priority over the active app.
5. Say “open Chrome” with **Ctrl + Space** or the microphone button. No window selection is needed. For repeated requests, choose **Hands-free** and confirm. For up to five minutes, nearby voices can issue commands between tasks. Say “stop listening” between requests or click **End voice** to finish. Hiding the window ends hands-free listening.
6. Choose Stop or press **Esc twice within a second** to cancel. Decline any open confirmation. Cancellation cannot undo input already sent. The arrow button hides Halodive in the tray. Close the window to quit.

| Mode | Behavior |
| --- | --- |
| Preview | Shows the next step without sending input. |
| Guide | Explains the next step and can show a labeled point, arrow or highlight. |
| Background | Default mode. Spoken scroll commands and supported app launches or switches run immediately. Links, typed launches and model actions require approval. Some apps ignore window messages. Use Drive for those apps or modifier shortcuts. |
| Drive | Brings the window forward and uses real mouse or keyboard input. Supports pointer movement and dragging. Move the mouse during planning to interrupt. |

Offline examples include “page up”, “again” after scrolling, “zoom in”, “next tab”, “press control+f” and “open Notepad”. Quote literal text that sounds like a task.

Try “switch to Chrome and scroll down” or “open Chrome and go to example.com”. Supported apps include Chrome, Edge, Brave, Firefox, Opera, Notepad, Calculator, Paint, File Explorer, Word, Excel, PowerPoint, VS Code and VLC when installed. A task can include up to four explicit app requests. Preview and Guide leave apps untouched.

## Voice and vision options

Run ./install-voice.ps1 in PowerShell to install the optional English Whisper model and whisper.cpp CLI for your Windows account. The script checks both downloads against pinned SHA-256 hashes. Without this package, speech uses Windows dictation. Short scrolling and app commands use a local Windows speech grammar when available. Other speech uses Whisper or Windows dictation. Audio stays in memory on the PC. Choose Preview to inspect a spoken command without acting.

- **OpenRouter** defaults to nvidia/nemotron-3.5-super-vl:free. A key is required and free availability varies. There is no automatic paid fallback. If you see a rate limit, wait or select Ollama.
- **Ollama** defaults to qwen3-vl:2b. Run "ollama pull qwen3-vl:2b" once if the model is missing. Start Ollama and select it in Settings. The saved OpenRouter key stays encrypted when switching to Ollama. To forget it, switch back to OpenRouter, uncheck Remember and save.
- If the background window has multiple text fields and no focus, select Drive and focus the intended field. Background mode can use a single visible standard Windows edit field when the approval dialog takes focus.

## Model settings and privacy

Built-in commands run locally. For screen questions choose Ollama or LM Studio with a local vision model, or enter a model ID and API key for OpenAI, Gemini, Anthropic or OpenRouter. Model names are editable examples. Local servers must already be running on port 11434 or 1234 respectively. Cloud usage may cost money.

Halodive asks before sharing a window for a vision task, including in Preview. The provider receives your request, client-area screenshots, prior steps and up to three recent exchanges for the same window and model. Clear Activity to forget that context. Visible sensitive content is not masked. Minimized, elevated, protected and GPU-rendered windows may fail or return blank images. Verify the target before approving each step. A task stops after eight iterations or before repeating an action.

The API key stays in memory unless you opt in to Windows user-scoped DPAPI storage. Preferences live in %LOCALAPPDATA%\Halodive\settings.json. Quit Halodive and remove its local data folder and executable to uninstall.

## Build and test

Run these commands in 64-bit PowerShell with .NET Framework 4.8. The build downloads the pinned CPython 3.13.12 embeddable x64 archive from python.org and verifies SHA-256. Supply -PythonZip with a local archive for an offline build. No pip packages are needed.

~~~powershell
.\build.ps1
py -3.13 -IB tests\test_engine.py -v
.\tests\voice-scroll.ps1
Start-Process .\dist\Halodive.exe -ArgumentList '--self-test preview.png' -Wait -PassThru
~~~

Close any running instance first. The voice-scroll test speaks “scroll down” into an in-memory stream and checks that the packaged app scrolls a disposable Windows control before release and keeps the same position after release. Run .\tests\voice-scroll.ps1 --chrome to actually launch Chrome with synthesized speech. The self-test renders the desktop and settings, captures its own window, loads dictation grammar if available and runs a packaged offline preview. Engine tests use a disposable off-screen Windows edit control. They do not contact providers.

## Source

The WPF desktop owns selection, approvals, dictation and capture. The per-task worker speaks JSON over redirected pipes. No resident server or external checkout is required.

The command grammar, address checks and input packets adapt code from [Freefall](https://github.com/walidboulanouar/freefall/tree/b015caacb838178b6cb7855e0b2e413e052725a5/src/freefall) under the [MIT license](LICENSE). The runtime includes the Python Software Foundation license. Continuous audio/video streaming to a model, MCP and accessibility-tree navigation are outside this preview.
