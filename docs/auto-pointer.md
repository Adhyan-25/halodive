# Auto cursor on Windows

Auto is the desktop default. Try “Click Export,” “Hover over Search,” or
“Drag from left to right.” Keep the shared window in front during a complex
Live view task. The planner can use the pointer even if the request never
mentions a mouse. Dry run, Guide, Background and Drive remain available.

## Where the time goes

The previous run took 12.09 seconds for local Qwen vision inference on a
simple white panel. The new desktop can solve this case without inference.
These are individual measurements from one Windows PC, with a warm worker
and an isolated 520 × 320 client window. The timer started when the desktop
received each command as text. It excludes microphone and transcription time.

| Command | Time to finish |
| --- | ---: |
| Click the white panel once in its center, below the instructions | 312 ms |
| Click Pointer test target | 276 ms |
| Hover over Pointer test target | 163 ms |
| Move the cursor to the center | 7 ms |
| Drag from left to right | 35 ms |
| Scroll down | 9 ms |
| Click the white panel | 72 ms |

The disposable app recorded the center click at (259, 211), a label click
at (166, 44) and a drag from (52, 160) to (467, 160). The same local
commands also ran with the planner disabled.

For “Perform the next step in this form,” a loopback server streamed a
scripted click through the Windows planner. First mouse-down took 536 ms
after preparation and 238 ms on the next turn. Both clicks moved the real
cursor. The server provided the coordinates immediately. Real provider
inference, network delays and startup before preparation finishes add time.
There was no side-by-side run of Freefall on this PC.

## Design references

The Windows implementation draws on these projects.

- [Freefall](https://github.com/walidboulanouar/freefall#live-mode-preview)
  uses accessibility information for locating controls before visual inference.
- [OpenSkydive](https://github.com/nafisfaysal/OpenSkydive/blob/19fe5746dcef0e3807832d751f99ca3d62f86625/Sources/OpenSkydive/ExactLabel.swift#L3-L70)
  informed the exact-label and single-match checks.
- [OpenSky](https://github.com/saadkamal/opensky/blob/f4297133d033dbf7a9b4f78dccafbbd81d03b69b/app/controls/windows.js#L86-L106)
  informed Windows UI Automation caching and the
  [bounded text lookup](https://github.com/saadkamal/opensky/blob/f4297133d033dbf7a9b4f78dccafbbd81d03b69b/app/pointing.js#L1-L6).
- [Altitude](https://github.com/carbongotfound/altitude/blob/2bc7d2fad6f7316f2bdc336d62c91a6e3daef21b/Sources/AltitudeCore/Input.swift#L43-L83)
  informed pointer feedback and user takeover.
- [localdive](https://github.com/EschatiaLabs/localdive/blob/9e6217feba50e05bdad009c0b4962cd95613381b/src/localdive/actions/input.py#L183)
  informed immediate motion. The halo draws independently of input.
- [Opendive](https://github.com/BOT-HARI-01/opendive/blob/26b19480a0f2242c9326e4c28e0b4693c1092bc4/src/core/latency.ts)
  informed the adaptive wait for changed frames after an action.

## Checks

The local route uses the selected window's client coordinates. Only a
unique match becomes an action. Windows verifies the window and a fresh
frame before delivery. A missed lookup can use the configured vision
planner. A declined action or an attempted click is never automatically
replayed by another input channel.

Live view prepares a local connection to the private Windows client as the
session starts. The preparation message contains window identity and model
settings. It excludes speech, history, screenshots and credentials. The client
waits for an authorized turn before capturing or sending input. The normal
Live view feed remains separate. Access mode changes stop the session.
