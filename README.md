<h1 align="center">Halodive</h1>

<p align="center"><strong>A voice and screen assistant for Windows.</strong></p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="#what-it-can-do">Features</a> ·
  <a href="#architecture-and-workflow">Architecture</a> ·
  <a href="#windows-benchmarks">Benchmarks</a> ·
  <a href="#command-line">Command line</a> ·
  <a href="#live-view-preview">Live view</a> ·
  <a href="#build-and-test">Build</a>
</p>

<p align="center">
  <img src="docs/media/halodive-api.gif" width="800" alt="Halodive hears a question about three teams and identifies Lake as the team with the largest gain. The wait time is illustrative.">
</p>

**Which team had the largest gain?** The demo shows how a request and answer appear in Halodive. The GIF illustrates the API wait. The [action benchmark](#windows-benchmarks) also includes the work to carry out a command.

## What I built on top of Freefall

[Freefall](https://github.com/walidboulanouar/freefall/tree/b015caacb838178b6cb7855e0b2e413e052725a5) was a reference and a source of some adapted MIT-licensed code. [OpenAI’s Skydive](https://openai.com/index/meet-skydive/) inspired the voice-and-screen experience. I built Halodive’s Windows desktop experience on top of that starting point, including the floating voice workspace, local model setup, and a Windows command path that runs supported shortcuts without a cloud model.

I focused the performance work on two paths:

- **Screen questions:** I added a read-only fast path that starts local Whisper during a pause and sends the verified transcript and latest window image to Terra Fast. In a [three-trial replay per build](docs/windows-comparison.md#current-build), the median time from speech ending to the correct answer fell from **3.35 s to 2.62 s (22%)** versus the previous Halodive Fast build. Both builds answered all three questions correctly.
- **Everyday commands:** Supported shortcuts such as “scroll down” bypass the model entirely. The [Windows benchmark](docs/windows-comparison.md#earlier-measurements) measured **201 ms median** from the last voiced sample to visible movement across 20 warm local trials, excluding startup.

These measurements are from one Windows PC, not head-to-head comparisons with Freefall or Skydive. Thanks to the Freefall contributors for making their work available.

## Where Halodive shines

I’m a student building a voice assistant for Windows. I wanted to scroll a page, ask a question about it and change my mind halfway through, all from the same mic.

- **Everyday commands stay on your PC.** Say “scroll down” or “next tab” without an API key.
- **Switch between local and cloud vision.** The setup screen checks RAM, graphics memory and free space, recommends a model and lets you download it through Ollama. You can also use your ChatGPT sign-in or a provider key.
- **Interrupt a slow answer.** Say “cancel task” to stop the current request while keeping the mic on for your next command.
- **Keep the app out of the way.** The mic collapses the workspace into a floating halo. Double-click it to reopen the conversation without ending the session.

Local vision runs on your own CPU and GPU, so model size, available memory, and other
apps competing for hardware affect response time. Small models may miss details, and
large models can take a long time to load. Free cloud providers can queue requests or
apply rate limits. Halodive uses smaller screenshots to reduce processing and transfer
time, which can make small text harder to read.

## Architecture and workflow

1. **Listen.** The Windows desktop reads 16 kHz mono audio in 40 ms blocks.
   Live view checks the selected window up to four times per second. It
   downscales images to 768 pixels on the long edge and skips unchanged frames.
2. **Choose a route.** Windows recognition and local Whisper check for complete
   commands while you speak. A supported shortcut can start immediately.
   On ChatGPT Fast voice, a likely English screen question starts a local
   transcription during the pause. New speech invalidates an unfinished guess.
3. **Plan.** GPT-6.1 Terra Fast can answer a verified question from the transcript
   and screenshot. This route has no tools. GPT-6.3 Astra handles speech clips,
   mixed instructions and follow-ups. Both use one signed-in Codex client.
   Optional Realtime uses a streaming API connection. Local Ollama uses
   the separate text and vision planner.
4. **Act and check.** The desktop checks the target, permissions and screen
   before delivering input. The worker reports the result before the next step.
   A new instruction can interrupt the planner or cancel the remaining steps.
   Say **cancel task** to keep listening or **stop listening** to end the session.

The [desktop audio loop](desktop/Realtime.cs) feeds the [session controller](engine/realtime.py).
The [ChatGPT planner](engine/chatgpt_live.py) proposes actions. The
[Windows worker](engine/dive.py) validates them and [delivers input](engine/windows.py).

## Windows benchmarks

### What got faster on my PC

I replayed “scroll down” against a Windows text box and timed the first change in its visible line number. The new build took **161 ms median**, down from **277 ms** on the previous build. Windows checks speech more often while you're talking and can start decoding after one quiet 40 ms block. It still waits for a pause before accepting a standalone shortcut. A new syllable invalidates the pending match.

| Test | Earlier Halodive | Updated Halodive |
|---|---:|---:|
| End of synthesized speech to observed scroll, five runs per build | 277 ms | **161 ms** |
| Read a document title locally with Qwen3-VL 2B, five different titles | 16.33 s | **11.34 s** |
| Ten Windows OCR lookups on one unchanged image, total | 56.5 ms | **10.6 ms** |

The [speech replay](tests/VoiceScroll.cs) used a generated 16 kHz voice clip and an offscreen window. The five updated times were 378, 158, 146, 161 and 174 ms. A repeat on the build with live tab and zoom shortcuts took **183 ms median** (303, 153, 183, 166 and 320 ms). This measures a local scroll shortcut. A headset, an app launch or a complex voice request can take longer.

The [local vision test](tests/local_title_latency.py) used Ollama on a GTX 1650 with partial GPU offload. Both builds got all five titles right after one warm-up. The faster prompt is limited to simple heading and title questions. It got a table comparison wrong in testing, so comparisons still use the full planner. The [cursor test](tests/PointerLookup.cs) measures label lookup only. Halodive reuses recognized text while the frame is unchanged and checks the window again before acting.

Live ChatGPT sessions can reuse the signed-in Codex process for the same window while starting a fresh thread for each request. Halodive now takes the latest frame after speech verification and reads complete actions from streaming responses on supported routes. Cancelling a Whisper CLI job also stops its local process.

I couldn't verify a speed lead over [Freefall](https://github.com/walidboulanouar/freefall/blob/main/BENCHMARKS.md) or [Skydive](https://openai.com/index/meet-skydive/) using the same hardware, input and timing method.

### Simulated API actions

**About half a second for one action** if your API takes roughly 463 ms to return each step. The test uses **462.5 ms per call**, the arithmetic mean of four earlier simulated delays. This is a planning assumption. We haven’t measured an OpenAI service average.

Each row averages five warm runs on a Ryzen 5 3550H Windows PC. The clock starts with a prepared screen image and command, before JPEG encoding. It stops when the test app renders the changed frame. The total **includes** the HTTP time.

| Task | API calls | Mean HTTP time | Mean time to result |
| --- | ---: | ---: | ---: |
| Move a virtual cursor onto Details | 1 | 465 ms | **493 ms** |
| Click Details and display confirmation | 1 | 465 ms | **499 ms** |
| Scroll down three rows | 1 | 465 ms | **500 ms** |
| Type “Halodive benchmark” | 1 | 467 ms | **513 ms** |
| 2048-style board · one legal move | 1 | 465 ms | **497 ms** |
| 2048-style board · ten consecutive moves | 10 | 4.654 s | **5.014 s** |

**How to read this.** Halodive’s OpenAI client sends an image to a local test server that returns a scripted action after the fixed delay. Halodive validates the action and sends Windows messages to a private offscreen control. The pointer test uses Halodive’s movement packets to draw a virtual cursor. Each trial checks that the rendered pixels changed.

The tile test uses a fixed starting board, deterministic spawns and one request per move. It measures turn speed. It doesn’t test GPT’s strategy or estimate time to win. Speech recognition, screen capture, approvals, app-specific animations and physical display refresh are outside the timer. Everyday shortcuts can skip the API entirely.

[Raw results for all 30 trials](docs/benchmarks/action-latency.csv) · [Windows test code](tests/action_latency.py)

### Estimate timing with your own key

**Estimated total = measured total − measured HTTP time + (your average HTTP time × API calls).** For the click above, add about 34 ms to your own API response time. This assumes similar local processing and a single successful request.

To reproduce the table on Windows, run these commands from the repository root. The default test needs no key and sends nothing to the internet.

~~~bat
py -3.13 -m pip install "Pillow>=10.1"
py -3.13 tests\action_latency.py --runs 5
~~~

To measure a real provider, set `OPENAI_API_KEY` securely in your environment and replace `YOUR_MODEL_ID` with a compatible vision model. The first command makes five billable requests using a generated image. The second runs locally. Replace `YOUR_MEAN_MS` with the reported mean in milliseconds. A real task can take longer if it requires more reasoning or retries.

~~~bat
py -3.13 tests\api_latency.py --provider OpenAI --model YOUR_MODEL_ID --runs 5
py -3.13 tests\action_latency.py --delay-ms YOUR_MEAN_MS --runs 5
~~~

## Install

**Already using [HALO Desktop](https://github.com/Adhyan-25/HALO/releases/latest)?**
In Workbench, choose **+ → Halodive**. Choose **Dictate a prompt**, speak, then
choose **Done** to add text to your draft. Review it before sending. Esc discards
the recording. This uses local Whisper when installed or Windows English dictation
when available. Choose **Open Windows controls** for the full Halodive workspace.
It has separate model and sharing settings. Opening the picker does not turn on
the microphone or share a window.

### Standalone installation

**Windows 10 or 11 x64 · .NET Framework 4.8 · unsigned preview**

1. Extract the whole Windows ZIP to a writable folder, or [build from source](#build-and-test).
2. Double-click `Halodive.exe` to open the voice workspace. It unpacks its runtime under `%LOCALAPPDATA%\Halodive`.
3. Choose local AI or an API key below. For shortcuts alone, close setup and leave the provider on **Offline**.
4. Select **Dry run**, hold **Ctrl + Space**, say “scroll down” and release.
   Halodive previews the command without sending input.
5. For real input, select a window at the top of the workspace and switch back to
   **Auto**. This is the default when Halodive opens.
   Start with a disposable document or a page you can safely scroll.

Click the mic to start listening. After any window-sharing prompt, the workspace folds into the floating halo. Press **Esc** twice to stop.

For a shortcut, right-click `Halodive.exe` and choose **Send to → Desktop (create shortcut)** under **Show more options** on Windows 11. Leave the launch arguments empty. Double-click the shortcut or the floating halo to reopen the running workspace and keep your voice session.

### Update Halodive

The Windows release series starts at **0.0.0**. Open **Settings → Updates → Check for updates**. For a private repository, install GitHub CLI in its default Windows location and sign in with an account that has access. Halodive checks stable GitHub releases tagged `desktop-vX.Y.Z` and ignores older preview tags. Choose **Install and restart** to replace the app. Save pending settings first.

Maintainers should attach `Halodive.exe` with the same assembly version as the tag. The updater checks GitHub’s SHA-256 digest, version and embedded package before restarting. It keeps the previous executable beside the app. The Windows build folder must be writable.

### Connect an API key

1. Choose **Use an API key instead** during the first scan, or open **Settings → Models** later.
2. Under **Vision provider**, select the service that issued your key, such as OpenRouter, OpenAI, Gemini or Anthropic. Keep the suggested **Model ID** or enter a vision model available to your account.
3. Paste the key into **API key**. Check **Remember this key with Windows encryption** to store it under your Windows account. Otherwise enter it again after quitting. Choose **Save settings**.
4. Select a disposable Notepad document with a test heading and ask “What is the heading?” Cloud requests can share window contents. If the provider refuses the request, check the key, credits and access to the selected model.

### Set up local AI

On first launch Halodive scans your PC and recommends the largest listed model that fits the estimated memory and storage requirements.

1. To reopen the scan, select **Set up local AI** in the sidebar. The scan reads RAM, GPU memory
   and disk space locally. If Ollama is missing, choose **Install / open Ollama**, run the [Windows installer](https://ollama.com/download/windows),
   start it and choose **Scan again**. The setup panel connects to `127.0.0.1:11434`.
2. Choose the recommended model. **Download model** starts an Ollama download
   and checks the result using a generated number card. For an installed model use
   **Test vision**. Select **Use locally** to save and return to the workspace.
3. Under **Settings → Models**, try **Download or test quick answers** to add
   [Qwen3 0.6B](https://ollama.com/library/qwen3:0.6b) (about 523 MB).
   A successful test checks the option. Save to enable it.
4. For a local check, open a disposable Notepad document, type a short heading,
   select the window and ask “What is the heading in this window?” Keep the
   provider set to Ollama for local planning. No cloud key is required.

| Local vision planner | Suggested RAM | Dedicated GPU memory | Approximate download |
| --- | ---: | ---: | ---: |
| [Qwen3-VL 2B](https://ollama.com/library/qwen3-vl:2b) | 8 GB | CPU possible | 1.9 GB |
| Qwen3-VL 4B | 16 GB | 6 GB | 3.3 GB |
| Qwen3-VL 8B | 24 GB | 10 GB | 6.2 GB |

These are Halodive's estimates. Keep another 2 GB free for setup. Pick a smaller
model if other apps use much of your RAM or GPU. Live view loads the local
vision model before the quick-answer model to help both fit in memory.
The first load can take tens of seconds. Local Windows commands still work
while the models load. If the models keep reloading, disable quick answers.
For manual installation use `ollama pull qwen3-vl:2b` and optionally
`ollama pull qwen3:0.6b`. Scan again after the downloads finish.

## How it works

1. **Listen.** Start listening with the microphone button or hold the talk shortcut.
2. **Decide and plan.** The local decider handles [Windows commands](COMMANDS.md),
   time, date and arithmetic. With **Quick answers** enabled, Live view can
   start answering a short factual question while you speak. Qwen3 0.6B receives
   only the question text on this PC. Halodive uses the reply only if the final
   question matches. Once the desktop worker gets the final text, it waits
   up to 650 ms for this reply. If the model declines, fails or times out,
   Halodive falls back to your configured planner. Window questions and
   complex tasks go straight to the planner. Paid realtime sessions use
   their own model.
3. **Check.** Halodive applies the selected mode, checks the target, and asks for confirmation
   where required before sending input.
4. **Act.** Windows handles the input. Approved model-assisted Background tasks can use the
   bundled Rust companion and a planner connected over loopback.

The WPF desktop talks to its embedded Python worker over JSON pipes. Normal
desktop use does not require starting a separate Halodive server.

## What it can do

- **Floating halo.** Click once to toggle the mic. Double-click to open the workspace
  without changing the mic state. Drag to reposition or right-click for options.
- **Local voice commands.** Use everyday requests for scrolling, opening supported apps and
  basic browser navigation, without setting up a model.
- **Model-assisted window questions.** Ask what is visible in a window, or continue with a
  follow-up when the target and model are unchanged.
- **Spoken sequences.** Separate steps with “then.” During hands-free use, Halodive can queue
  up to three follow-up commands, even while an app is opening.
- **Voice Lab.** Open **Settings** (gear) and choose **Start Voice Lab** to try local speech against an
  in-app demo. The demo pointer stays inside the pane and does not move the Windows cursor.

## Command line

Open the extracted folder in File Explorer, enter `cmd` in the address bar and press Enter. Keep `halodive.cmd` and `halodive-cli.ps1` beside `Halodive.exe`. The package includes Python. If you opened Command Prompt elsewhere, first run `cd /d "C:\path\to\your\extracted\folder"` with your actual folder.

~~~bat
start "" ".\Halodive.exe"
halodive.cmd --version
halodive.cmd --help
halodive.cmd speech-model status
~~~

Run these examples individually. The first previews a scripted command. For the second, finish local setup first and substitute your downloaded model tag. The CLI has separate provider settings and can capture a display even in dry run. Keep keys out of command arguments.

~~~bat
halodive.cmd run --provider fake:demo --text "scroll down"
halodive.cmd run --provider ollama:qwen3-vl:2b --text "Describe this screen"
halodive.cmd bench -n 1
~~~

Add `--live` to a run only when you want real input. To start in floating mode after quitting, run `start "" ".\Halodive.exe" --compact`. For optional local Whisper, run `powershell.exe -NoProfile -File ".\install-voice.ps1"` and restart the desktop app.

| CMD reference | Purpose |
| --- | --- |
| `halodive.cmd run --help` | Text, WAV input, speech language, provider, capture and live control |
| `halodive.cmd doctor --help` | Check provider and environment setup |
| `halodive.cmd models --help` | List public model catalogs |
| `halodive.cmd speech-model --help` | Check, download or remove CLI speech models |
| `halodive.cmd bench --help` | Capture and provider timings |
| `halodive.cmd replay --help` | Inspect a timing log |
| `halodive.cmd notes --help` | Manage per-app instructions |
| `halodive.cmd serve --help` | Start the planner server |
| `halodive.cmd mcp --help` | Connect an MCP client |

See [CLI setup](CLI.md) for optional source packages and [voice commands](COMMANDS.md) for supported phrases.

## MCP

The packaged CLI includes an MCP server for clients that support the Model Context Protocol.
It uses standard input and output by default and also supports HTTP. Use the local transport
and connect only clients you trust. The MCP server is separate from the desktop controls.

~~~powershell
.\halodive.cmd mcp --help
~~~

## Live view (preview)

Choose **Restricted** or **Full access** in the workspace. You can also right-click
the floating ring and select **Full access** before starting. Restricted is the default.
Full access lets supported Auto, Background and Drive steps, such as typing, clicks and
app switches, proceed without another step confirmation. This applies to subsequent
requests in the same session. The planner can make mistakes, and nearby voices can
trigger actions. Use this mode only when you can supervise it. Stopping resets access
to Restricted. Windows permissions, blocked actions and target validation still apply.

Choose a window and provider before starting **Live view**. A new remote session asks once
before sharing starts, whether you start it from the workspace or a microphone control.
Review the recipient and what will be shared, and expand **Window details** to check the
window. This does not add a confirmation to each supported step in Full access.

If no window is available, starting the microphone with a remote provider starts voice-only.
Select a window and start **Live view** to share it. Choose **Voice only** in the sidebar
or the floating ring’s menu for local commands without Live view.

### Controlling a third-party app

Select the app's window and start the mic. **Auto** uses the real cursor when
you ask to click, hover over or drag a control. Try “Click Export” or “Hover
over Search.” Ordinary commands such as scrolling keep using window input.
During Live view, the planner can also use the cursor for a step within a
larger task when the shared window is in front. Access settings still apply.

Halodive looks for the exact control name using Windows accessibility data,
then checks for a matching line of visible text using Windows OCR. It can
also find simple colored rectangles such as “the white panel.” These lookups
work locally. Be specific when several controls have the same name. If a target
is missing, the configured vision planner can look for it in a shared window.
This can take several seconds, particularly on a CPU or a busy free service.

Choose **Drive** to keep using foreground input, or **Background** to keep
the pointer still. In Background, “Use the mouse to click Export” overrides
the setting for one task. Halodive avoids replaying an attempted click.
If Windows refuses focus, bring the app to the front and repeat the request.
Moving the mouse or switching focus during Drive planning interrupts the task.
Press **Esc twice** to stop. Elevated apps and protected windows may block input.

### Spoken follow-ups

In standard Live view, say **then** between instructions. For example, try
“Summarize this page, then open Notepad, then type that.” Halodive can start
each complete step while you're still speaking and carries the answer across
the app switch. Some screen lookups can start when two reliable transcripts
agree, even before a pause. Free-form dictation and sensitive requests wait
for the final transcript.

Halodive compares the final words with the steps it already sent and skips those
steps. If they differ, it stops the remaining sequence. It cannot undo an action
already sent. Live view can follow a verified spoken launch or switch. Clicking
into another app leaves the sharing target unchanged.

Hands-free listening continues until you stop it or the session ends. Nearby voices may be
recognized. The desktop shows when it is listening and shows a green indicator for Live view.
Say **stop listening**, use the stop control, or press **Esc twice**. Stop before stepping away.

## The Windows app

| Mode | What it does |
| --- | --- |
| Dry run | Shows the proposed step without sending input or drawing a marker. |
| Guide | Marks a location on the chosen window or describes a keyboard step. No input is sent. |
| Auto (default) | Uses the cursor for pointer actions and window input for routine commands. |
| Background | Uses window-scoped input. “Use the mouse to…” selects Drive for one task. |
| Drive | Uses the real mouse and keyboard in the foreground, including during Live view. |

Try **Guide** with “click Export” in a window with a visible Export button. Halodive tries local control lookup first. **Dry run** and **Guide** stay read-only when you start the mic. A question that needs a model may still request a screenshot. Switching modes ends the current voice session so an unfinished request cannot run in a different mode.

The default push-to-talk shortcut is **Ctrl + Space**. Hold it, speak a short command and
release. An explicitly selected window takes priority over automatic selection. If the app
you need is missing from the window list, open it, then refresh the list.

## Models and speech

| Option | When to use it |
| --- | --- |
| **Offline** | Built-in local commands, without a vision model. |
| **Ollama / LM Studio** | Window questions with a compatible local vision model. Start the local server first. |
| **OpenRouter / OpenAI / Anthropic / Gemini** | Model-assisted work with the selected provider. Set a model and credentials where required. Availability, limits and cost depend on the provider. |

Model providers are optional. Built-in local commands do not require OpenAI or a ChatGPT account. The model ID is editable. Ollama's example model is `qwen3-vl:2b`. On supported OpenRouter
Live view requests, the app can also prepare a local Ollama fallback if that model is installed.
Selecting a local provider is the way to avoid sending model requests to a cloud provider.
Select the provider at the bottom of the sidebar to open model settings. **Paid realtime** stays visible when enabled.

Speech uses local Windows recognition or an installed local Whisper option. See
[install-voice.ps1](install-voice.ps1) for the optional Windows Whisper setup. A physical
microphone, audio device and installed speech language can change recognition results.

### Speed and realtime audio

Halodive starts offline on a new PC. The default OpenRouter model uses the free tier
with local speech recognition. Free requests may queue or hit rate limits. An installed
local vision model can take longer to load and read images, especially on a CPU.
The desktop keeps Whisper loaded during a listening session when supported. Simple
spoken commands can run locally while the app prepares a longer screen request.

When Live view starts with a Qwen3-VL model from local setup, Halodive asks
Ollama to load it in the background. The preload contains no speech or screenshots.
For questions like “What website is this?”, Halodive can use visible browser text
while you speak. It checks the final wording and window image before using an early
answer. A matching local request keeps its original 60-second deadline.

Standard Live view keeps the latest image of the shared window in memory on your PC.
It aims for two captures per second while listening quietly and four during speech
or a task. Actual speed depends on your PC and the app. Idle captures stay local.
When the window changes, Halodive discards outdated browser text and checks any
pending plan against the new image before using it.

The first complex spoken action starts a planner session for that window. During
the task, the Windows client sends changes to the local planner and refreshes it
once a second even if the image stays still. Screen refreshes alone don't call a
cloud model. Between tasks, the desktop resumes sampling and the planner connection
stays available. Switching the shared window, opening Settings or stopping Live view
ends that session. Providers can close idle connections and charge per request.

Desktop snapshots use a 768-pixel long edge. The native Background companion caps
frame width at 960 pixels. Both use JPEG quality 58. Smaller frames can reduce
transfer time and make fine text harder to read. Enlarge small text before asking.

**Settings → Voice → Stream microphone audio and window updates** opts into a separate
voice model for Live view. This overrides the model ID for that session, even
when the saved ID ends in `:free`.

With **ChatGPT** selected, sign in to Codex on this PC. This mode requires
GPT-6.3 Astra with audio and image inputs on your plan. No API key is used.
The app keeps Codex connected, buffers microphone audio and watches the selected
window for changes up to four times per second. During speech it sends short
WAV clips and an image to Astra. The first request starts after about 1.3 seconds
of buffered audio or at a pause. Further requests use the latest audio and
window. As soon as speech ends, Halodive replaces any unfinished preview with
the complete request. Nearby voices may be included and requests count against your
plan. Windows checks for a local command during pauses. Supported commands
include scrolling, tab switching, zoom, browser navigation, app launches and
exact control labels in Auto or Drive mode. Join clear commands with “then”.
Halodive checks each step against the current window and stops a sequence if a
step fails. A rejected or interrupted step is never a reason to retry it.
Start another instruction to interrupt pending reasoning or the rest of a task.
Say **“cancel task”** or **“stop”** to cancel and keep listening. A single
app launch can finish first so a follow-up reaches the new app. Completed
actions stay in place. During spoken playback, use a stop phrase first so the
speaker audio isn't taken as a new instruction.

In **Settings → Voice**, **Fast voice** requests higher priority from Codex
for voice sessions and enables the Terra question route when available.
It uses more of your ChatGPT allowance. Turn it
off for Standard. This setting leaves other Codex sessions unchanged.

Say “stop listening”, click the mic again or press Esc twice to stop. To keep
microphone audio local and send only transcripts and images, leave streaming off.

OpenAI, Gemini and OpenRouter require paid realtime API access.
The app keeps a connection open, sends microphone audio and changed frames, and checks
each proposed action before dispatch. Click the mic again or press Esc twice to stop.
A disconnect stops the session. No paid connection is opened by default.

Halodive adapts two ideas from [OpenDive](https://github.com/BOT-HARI-01/opendive).
In English, say **next tab then read the heading**. Once Halodive recognizes
the first command and the start of the next one, it can switch tabs locally
while you keep talking. The same shortcut works for **previous tab**, **zoom in**
and **zoom out**. If the model requests the same key combination in that turn,
Halodive reuses the first result.

For paid realtime sessions, Halodive trims long quiet gaps locally. It keeps
up to 320 ms of preceding audio and at least 520 ms after activity to preserve
speech boundaries. In [a synthetic test](tests/RealtimeAudioCheck.cs) with
one second of activity and nine quiet seconds, the filter forwarded 58,880 of
320,000 bytes of raw audio (81.6% less). Background noise can reduce the savings.
This measures audio volume only. Provider charges and response time can vary.

## Command grammar

| Say | Result |
| --- | --- |
| `scroll down` | Scrolls the selected area, or shows the step in Dry run. |
| `open Chrome` | Opens Chrome if installed. |
| `go to google.com` | Requests navigation. The direct route is limited to supported browser and session contexts. |
| `type google.com` | Enters text; it does not submit the address. |
| `open Notepad then type hello` | Opens Notepad and requests typing as a separate step. |
| `stop listening` | Ends the hands-free voice session. |

For sequences, use **then** or **and then**. Quote literal text that contains command words.
Outside Live view, use **ask Halodive** before a model request during a hands-free local session.
In Restricted mode unfamiliar apps can require a separate path or window confirmation.
In Live view an unmatched app name can also be an instruction for the planner,
such as opening a named section of the shared window.

## What leaves your computer

- Paid realtime Live view keeps the microphone active and shares audio, including
  nearby voices, and changed images of the shared window until stopped. Quiet
  gaps are trimmed on the PC.
- Standard desktop speech recognition runs locally. With a remote model, selected window images,
  provisional or final transcribed text, recent task context, and relevant accessibility
  information can be sent to the provider. The model can see sensitive material visible in
  the shared window; choose the target carefully.
- Ordinary desktop capture and Live view use the selected window. An approved native Background
  task may read all visible windows and accessibility information for the selected process.
  These are different scopes. Desktop behavior should not be inferred from CLI capture options.
- If you enable OpenAI cloud speech, reply text can be sent to OpenAI for synthesis.
- A remembered API key uses Windows user-scoped DPAPI storage. Preferences and the extracted
  runtime live under `%LOCALAPPDATA%\Halodive`. Review the app's settings before sharing a screen.

## Safety

- Use **Dry run** to inspect everyday local commands without sending input. Dry run does not
  override data-sharing rules for model-assisted requests.
- Verify the target and provider before sharing. In Restricted mode navigation and certain
  spoken commands run directly. Full access can execute steps without asking again, including
  steps that would otherwise require confirmation.
- **Esc twice** stops the active session. Stop does not undo input already sent. Windows can
  refuse focus or input for an elevated, protected or unsupported window; do not bypass that
  restriction to make a task work.

## Build and test

Use 64-bit PowerShell on Windows, .NET Framework 4.8, Python 3.13 x64 with pip
and stable Rust 1.85 or newer. The MSVC Rust toolchain needs the Visual Studio
C++ build tools and a Windows SDK. Run these commands from the repository root.

~~~powershell
$stage = Join-Path $PWD ('dist\windows-' + [guid]::NewGuid().ToString('N').Substring(0,8))
.\bootstrap.ps1 -PythonPath (py -3.13 -c "import sys; print(sys.executable)") -Destination $stage
~~~

The script installs dependencies into a fresh build folder, compiles Rust with the
lockfile and includes third-party notices. Use `-UseUv` with uv if preferred.

The build checks the pinned CPython archive, embedded imports and an offline command preview.
Pass `-PythonZip` with a local archive to avoid downloading it during this step.

~~~powershell
$check = Start-Process (Join-Path $stage 'Halodive.exe') -ArgumentList '--verify-package' -WindowStyle Hidden -Wait -PassThru
if ($check.ExitCode -ne 0) { throw 'Package verification failed.' }
.\tests\voice-scroll.ps1 -AppDir $stage -LiveFixture
~~~

The Live fixture uses generated speech, a disposable Windows window and simulated
providers. It checks that planning can start during speech, that a streamed step executes
once, and that the realtime connection carries audio, window updates and tool results.
These checks do not measure paid or free provider speed, physical headset accuracy or full
upstream parity.

## License

[MIT](LICENSE). Halodive adapts code from [Freefall](https://github.com/walidboulanouar/freefall/tree/b015caacb838178b6cb7855e0b2e413e052725a5),
copyright © 2026 Freefall contributors. The embedded Python runtime carries its own
Python Software Foundation license. Windows packages include dependency notices under
`ThirdParty`. Ollama, model weights and optional Whisper downloads are separate.
