# Halodive on Windows

Measured 18 December 2026 on a Windows PC with a Ryzen 5 3550H. Connected tests used the signed-in Codex client. Synthetic English speech played at normal speed. The only targets were an offscreen Windows test window and a local page in an isolated Chrome profile. The physical microphone stayed off.

## Current build

The desktop can start local Whisper during a pause, verify that no new sound arrived, and send a finished English question plus the latest window image to GPT-6.1 Terra Fast. The read-only model has no tools. On a mixed instruction, missing transcript, unsupported model or request for an action, the audio planner remains available. A single signed-in client handles both routes.

| Task | Individual times in milliseconds | Median |
| --- | --- | ---: |
| Compare the three rows, Whisper and Terra Fast | 2610, 2618, 2861 | 2618 ms |
| Same task in the prior Fast build | 3221, 3810, 3345 | 3345 ms |
| Force “scroll down” through the Terra Fast planner | 4688, 3497, 4633 | 4633 ms |
| Warm local shortcut in the same session | 353, 171 | 262 ms |

The table question improved by 727 ms (22%). Both builds returned all three winners correctly. Smaller reader candidates made mistakes on these comparisons and were dropped. The forced scroll test disables the shortcut on purpose. Its median time from request to proposal was 2515 ms. Local recognition and preparation took another 1817 ms at the median, with substantial variation. These medians come from separate columns and need not add up to the median total. The first local scroll took 2528 ms and is separate from the two warm scrolls.

In actual Chrome the Windows app answered the table question, started a second model request and cancelled it 286 ms and 301 ms after the replacement audio began in two runs. The test checked for a Codex cancellation acknowledgement, a single delivered scroll, page movement reported by the local page itself and the same open voice session. It rejected unrelated input and stale answers.

## Estimating a connected Realtime API

The test uses the OpenAI Realtime adapter with an in-memory peer. It receives 24 kHz audio converted from the Windows microphone format, observes a 140 ms silence rule, accepts the window image and returns one completed scroll tool call. The desktop validates the proposal and delivers input. A separate observer verifies that both the first visible line and the rendered glyphs changed.

| Assumed network and model time after speech detection | Measured median to visible movement | Range, three trials |
| ---: | ---: | ---: |
| 100 ms | 320 ms | 318–497 ms |
| 250 ms | 454 ms | 449–483 ms |
| 500 ms | 719 ms | 702–720 ms |
| 1000 ms | 1219 ms | 1204–1221 ms |

Subtracting the actual simulated delay in each trial and taking the median leaves **206 ms** for voice detection, buffering, dispatch and rendering. For an already connected session, estimate end-of-speech to first movement as **206 ms plus the network and model time to a completed action**. A service metric measured from the end of speech already includes speech detection. Avoid counting it twice.

This experiment sends no requests to a paid endpoint. It measures local overhead only. The current signed-in Terra interface takes text and images. [OpenAI's Skydive comparison](https://openai.com/index/meet-skydive/) uses visual reaction speed and a continuous audio and video pipeline. Its reported ratios cannot predict the time for this spoken command.

[Raw realtime trials](benchmarks/realtime-simulation.csv) · [Terra and local trials](benchmarks/terra-fast.csv) · [Screen questions](benchmarks/screen-questions.csv)

## Earlier measurements

| Test | Sample size | Result |
| --- | ---: | --- |
| Connect the ChatGPT session before playback | 1 warm-scroll session | 2.41 s |
| First scroll after connecting | 1 | 575 ms from last voiced sample to changed pixels |
| Warm scrolls with Windows recognition | 20 | 201 ms median, 237 ms p95, 179–240 ms range |
| Scroll with local shortcuts disabled | 3 | 3.17 s median request to proposal, 3.37 s median speech end to pixels |
| First action in a longer spoken request | 1 | The local scroll changed the window 4.11 s before speech ended |
| First action in a longer request with shortcuts disabled | 1 | Astra requested the scroll in 3.61 s. Pixels changed 4.78 s before speech ended |
| Window changes color halfway through a spoken question | 2 | Correct on both trials, 3.27 s and 3.49 s from speech end to answer |
| Explicit repeated command in one utterance | 2 | Two scrolls each time, 24 lines per trial, with the provider replaced by a test double |

Both longer requests started with a scroll and continued with a question. They used different utterance lengths. A negative end-of-speech time shows overlap with speech. It does not measure the time needed to complete the full request. The test verified one scroll, not the correctness of the answer about the rows. The separate color test checked the answer itself. Its first trial changed from red to blue and its second changed from blue to red.

The 20 warm trials excluded startup and rejected any model request. Each trial required an advance in the first visible line and a change in the sampled text pixels. The test samples at roughly 8–16 ms intervals. The p95 is the nearest rank. Results vary with CPU load, the recognizer, the network and plan availability.

## Faster screen questions and interruption

The same synthetic voice asked which team gained the most points from April to May. Each trial displayed a new three-row table with a different winner. The clock started at the last voiced sample and stopped when the correct answer appeared in the desktop activity log. Connection time is separate.

| Windows build and voice setting | Connect | Three correct answers (ms) | Median |
| --- | ---: | ---: | ---: |
| Previous build, inherited Codex setting | 2.895 s | 3310, 6294, 5845 | 5.845 s |
| Updated build, Standard | 2.687 s | 4002, 4611, 4044 | 4.044 s |
| Updated build, Fast | 2.440 s | 3221, 3810, 3345 | 3.345 s |

The updated build cancels an unfinished preview when the final audio arrives. The median with Fast fell by 2.50 s, about 43% relative to the previous build. Only the updated build explicitly sets and records the requested tier in the benchmark. Codex confirmed both selected tiers. An earlier run with no tier specified inherited Fast, so it cannot serve as a Standard measurement. One Standard attempt hit a provider error before the successful trials. These are small samples from one PC and connection.

In a separate Fast test with local shortcuts disabled, Astra scrolled once 4.77 s before the sentence ended. It read the changed window and correctly reported rows 13 and 14 about 3.63 s after speech ended.

| Interruption while a final Astra request was in progress | Local cancellation | Codex acknowledged |
| --- | ---: | ---: |
| Say a replacement command | 283 ms | 295 ms |
| Say “cancel task” and then give a new command | 284 ms | 294 ms |

Both timers start at the beginning of the new audio clip. Each test kept the original voice session, discarded the old answer and observed exactly one replacement scroll. The second test also checked that Windows recognized the cancellation phrase. A separate test with a simulated planner held the first Windows action open and confirmed that interruption skipped the rest of its sequence. Already delivered input stays in effect.

## Where the projects differ

These are comparisons with public project descriptions. We did not run competing apps on this PC.

| Project | Relevant comparison | Remaining difference or uncertainty |
| --- | --- | --- |
| [OpenSky](https://github.com/saadkamal/opensky#how-fast-is-it) | Reports 266 ms for a warm scroll on an M3 Max, also using 20 generated speech trials. | Different OS, speech recognizer and control. Its 1.16–1.31 s screen-change tests time a live model's tool request. Halodive measured a finished answer, which took longer. |
| [Freefall](https://github.com/walidboulanouar/freefall/blob/main/BENCHMARKS.md) | The local-shortcut simulation reports 875 ms to a scroll acknowledgement with simulated speech recognition and app response. Halodive has background control, Drive, Guide, local commands, provider selection and CLI tools. | This simulation cannot establish a ranking against a real Windows scroll. Full-duplex speech interruption and all provider combinations remain unverified. |
| [Skydive](https://openai.com/index/meet-skydive/) | Reports 17× and 26× speedups over its own ChatGPT computer-use baseline on visual reaction tasks. | Halodive's signed-in mode sends individual audio clips and selected-window images. It lacks Skydive's native audio and full-desktop video transport. No equivalent visual reaction benchmark was run. |
| [OpenSkydive](https://github.com/nafisfaysal/OpenSkydive#performance) | Halodive can use Windows accessibility and OCR for named targets in Auto or Drive, including polite click requests. | Its note benchmark is a different task. Real-world click accuracy, ambiguity and timing need more Windows fixtures. |
| [Localdive](https://github.com/EschatiaLabs/localdive#talk-to-your-computer) | Halodive has local transcription, Ollama setup, a floating mic and spoken stop commands. | Stopping during playback is narrower than natural interruption and correction. Microphone echo and headset behavior need hardware tests. |
| [Altitude](https://github.com/carbongotfound/altitude#use) | Halodive can follow approved app changes, point at controls and discard stale answers. | Long-running monitoring, arbitrary drawings, window layouts and steering are not feature-equivalent. |
| [Opendive](https://github.com/BOT-HARI-01/opendive#features) | Halodive has a selected-window feed, active speech checks and multiple live providers. | Linux accessibility badges, echo cancellation and background delegation use different implementations. The signed-in Windows adapter cannot promise the same behavior. |

## Reproduce on a built checkout

Use PowerShell with the Windows desktop package built and Codex signed in. Pass `-App` with the absolute path to a different build if necessary. These sessions can consume ChatGPT plan usage. Output goes into a unique directory under `build`.

```powershell
.\tests\speech-latency.ps1 -WarmScroll -Runs 20
.\tests\speech-latency.ps1 -Astra -Runs 3
.\tests\speech-latency.ps1 -ModelChain
.\tests\speech-latency.ps1 -ChangingWindow -Runs 2
.\tests\speech-latency.ps1 -LocalSequence -Runs 2
.\tests\speech-latency.ps1 -ScreenReasoning -Runs 3
.\tests\speech-latency.ps1 -ScreenReasoning -Runs 3 -Fast
.\tests\speech-latency.ps1 -Interrupt -Runs 2 -Fast
.\tests\speech-latency.ps1 -Chrome -Fast
.\tests\speech-latency.ps1 -TerraFast -Runs 3
.\tests\speech-latency.ps1 -RealtimeSimulation -Runs 3
```

For an update, repeat the same tasks and keep the connection times, cold trials, failures and warm distribution separate. Monitor app changes and sensitive steps with Restricted access enabled.
