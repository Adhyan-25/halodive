# Windows voice commands

Halodive handles short commands locally, including open, scroll,
page scroll, tab switching, zoom, browser find/back/forward/reload/new tab,
undo, explicit key chords, click, and quoted typing. These produce ordinary
actions and continue through Halodive's normal safety gate and confirmations.
Longer or ambiguous requests stay with the planner.

Windows uses `control` (Ctrl) for common editing shortcuts. Say `select all`,
`copy`, `cut`, `paste`, `undo`, `redo`, `save`, `print`, or `open a file` for
their standard Ctrl chords. `find`, `go back`, `go forward`, `reload`, and
`new tab` are recognized only when the reported target is a browser, with
Windows browser chords (Ctrl+F/R/T and Alt+Left/Right). File Explorer
can be launched as `File Explorer`, `Explorer`, or `Windows Explorer`.

| Target | Say | Windows shortcut |
| --- | --- | --- |
| Browser or Explorer | focus the address bar | Ctrl+L |
| Browser | show downloads / show browser history | Ctrl+J / Ctrl+H |
| Browser | reopen last closed tab | Ctrl+Shift+T |
| Explorer | focus the location bar | Ctrl+L |
| Explorer | create a new folder / rename | Ctrl+Shift+N / F2 |
| Explorer | go up one folder / show properties | Alt+Up / Alt+Enter |

Modifier shortcuts may briefly bring the selected window to the foreground.
Use **Dry run** to inspect the requested keys first.

## Mouse control

Leave **Auto** selected to use the cursor as needed. **Drive** keeps foreground
control on. In **Background**, prefix a single request with “use the mouse to”
or “use the cursor to”.

| Say | Effect |
| --- | --- |
| Move the cursor to the center | Move to the center of the selected window. |
| Drag from left to right | Drag across the middle, from 10% to 90% of the window width. |
| Right click | Click at the pointer if it is inside the selected window. |
| Click the Filter button | Find the named control in the selected window and click it. |
| Hover over Export | Move to the label without clicking. |
| Click the white panel | Click the center of a single matching panel. |

Center, top, bottom, left, right and the four corners work without a vision
model. Edges are inset by 10% to avoid resize handles. Auto and Drive can find
exact names, visible text and simple colored rectangles locally. Duplicate
matches need a more specific request. A shared window and vision model can
help with other targets. Esc twice stops the session.

The desktop answers `what time is it`, `what day is it` and `what is 6 times 7`
without a model. Arithmetic accepts two numbers and one operator. With quick
answers enabled, try `What is a comet?` for a short local definition.

These additions use only virtual keys implemented by the Windows input layer;
they do not invoke shell commands or change the safety policy. Say a complete,
direct phrase; requests such as `copy the link` or `rename the folder` remain
planner tasks rather than being reduced to a bare shortcut.
