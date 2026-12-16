# Progress log

Handoff notes so work can stop and resume cleanly. Newest first.

## 2026-12-16 · M2 perception: done

What works (`src/Skywin.Perception`)
- **`UiaTreeReader`**: one cross-process UIA call per snapshot (cache request over the whole subtree, control view, off-screen elements filtered by the provider). 5 s transaction timeout so a hung app can't stall the agent.
- **`ElementRegistry`**: short ids (`#42`) keyed on UIA runtime ids, stable across snapshots in a session; parents get lower ids than children.
- **`UiTreeFormatter`**: one line per useful element, e.g. `#5 checkbox "Remember" checked @58,201,104,24`. Drops unnamed layout panes (children move up), separators/thumbs, the title-bar subtree, off-screen subtrees and labels that repeat their parent's name. Password values are never read into memory, let alone printed. Element budget (default 400) with an "N more not shown" line.
- **`UiTreeDiff`**: `+` added / `-` removed / `~` changed lines by element id, so follow-up turns can send only what changed.
- **`UiaChangeWatcher`**: focus (global) + structure and property events (watched window). `WaitForChangeAsync` and `WaitForQuietAsync` replace fixed sleeps.
- **Capture**: GDI BitBlt of a window's visible bounds, `FrameSignature` (32×32 brightness grid) to skip unchanged frames and locate the changed region, `SetOfMarks` draws element ids on interactive elements, JPEG encode with long side ≤ 1568 px.
- **First-sight warm-up**: if the first read of a window has < 30 elements, wait 150 ms and read again (Chromium/Electron build their tree only once a UIA client asks).
- `bench/Skywin.Bench`: per-window timings and sizes; prints process names and numbers only.
- 51 tests pass (16 new pure tests + 4 desktop tests against a real WinForms window: roles, values, checked state, password hidden, stable ids, diff, events, capture + marks).

Gotchas found
- UIA returns a *default value*, not "not supported", for pattern properties on elements without that pattern (ToggleState came back "indeterminate" on everything). Always check `Is*PatternAvailable` first; the reader does.
- Chromium/Electron: first read of VS Code returned 14 elements, a re-read moments later returned 320. Hence the warm-up. One Electron app stayed at 16 elements (chrome only, web content not exposed) and Task Manager exposed 1 element: these need the pixel path.

Benchmark (dev laptop, 2026-12-16, Release build, 11 open windows)

| Window | Elements | Warm read ms | Text ~tokens (no coords) | Screenshot ~tokens | GDI capture ms |
|---|---:|---:|---:|---:|---:|
| Windows Terminal | 23 | 21–32 | 183 (131) | 1938 | 65–85 |
| Brave (web page) | 260 | 138–156 | 3023 (2356) | 1938 | 47–80 |
| Edge | 90 | 50–64 | 950 (733) | 1938 | 47–103 |
| UWP app (small) | 73 | 66 | 789 (542) | 1157 | 12–15 |
| UWP app | 100 | 130–138 | 1033 (741) | 1938 | 88–91 |
| VS Code (after warm-up) | 320 | 70 | 4156 (3162) | 1938 | 78–94 |
| Word | 163 | 287–293 | 1996 (1450) | 1938 | 97–98 |
| PDF viewer (Win32) | 47 | 85–128 | 526 (378) | 1938 | 91–101 |
| Electron app (large) | 146 | 736–809 | 1239 (866) | 1938 | 100–105 |
| Electron app (no web a11y) | 16 | 22–31 | 74 (53) | 1938 | 80–91 |
| Task Manager | 1 | 3–5 | 14 | 1938 | 80–82 |

Takeaways
- Most native apps: full UI as text in 20–300 ms at 5–15× fewer tokens than a screenshot. Web pages and VS Code are text-heavy (2–4k tokens), as big as or bigger than an image; diffs keep follow-ups small.
- Coordinates cost ~25–30 % of text tokens. Kept on by default (`FormatOptions.IncludeBounds`); revisit once the agent acts by id.
- The off-screen filter is a win on big trees (browsers, Word, UWP) and a small loss on a few apps; kept on.
- GDI capture is 50–100 ms per window. Fine for step mode; Windows.Graphics.Capture is the upgrade for live streaming (M8).
- Diffing two snapshots takes < 10 ms.

Next step (M3 actuation)
1. Add `src/Skywin.Actuation`: `SendInput` mouse/keyboard (every event tagged `InputSignature.AgentTag`), unicode typing, key chords.
2. UIA pattern actions by element id: `invoke`, `set_value`, `toggle`, `select`, `expand`, `scroll_into_view`; keep live `IUIAutomationElement`s for the last snapshot in the registry so ids resolve without a re-search.
3. Window tools: `focus_window`, `launch`, `open`; close/minimise via WindowPattern (title bar is no longer in the text).
4. Typed tool schema in one file (`Skywin.Core/Tools`), each tool running `SafetyController.CheckpointAsync()` first.
5. Dry-run mode: draw what would happen on an overlay instead of doing it. Tests against the WinForms test window (click, type, toggle).

## 2026-12-16 · M1 safety skeleton: done

What works
- `Skywin.slnx` with `Skywin.Core`, `Skywin.Safety`, `Skywin.App` (WPF) and `Skywin.Tests` (xUnit), .NET 10, warnings as errors.
- **Kill switch**: two Esc key-downs from the human within 500 ms stop the session, cancel `SessionToken`, and release any keys or mouse buttons the agent was holding.
- **Takeover**: any human key press, click or wheel, or mouse movement beyond 4 px, pauses a running session. Only the user can resume.
- **Agent input tagging**: every event Skywin injects carries `dwExtraInfo = 0x534B5957` ("SKYW"). Anything without that tag is the human, including input injected by other programs (on-screen keyboard, remote-desktop tools). This is stricter than checking the OS "injected" flag alone.
- **Hooks** (`LowLevelInputHook`): WH_KEYBOARD_LL + WH_MOUSE_LL on a dedicated message-loop thread; callbacks only enqueue, a second thread dispatches, so Windows never drops the hook for being slow.
- **Checkpoint**: `SafetyController.CheckpointAsync()` returns while running, waits while paused, throws `OperationCanceledException` once stopped. Every future action must call it.
- **Action log**: JSON Lines in `%LOCALAPPDATA%\Skywin\logs\actions-YYYY-MM-DD.jsonl`; panel can open or delete it.
- **App**: topmost control panel (bottom-right), tray icon (Show / Stop session / Exit), coloured status frame, demo session that logs a heartbeat each second and never injects input. App refuses to start if hooks can't be installed; manifest pins `asInvoker`.
- 35 tests pass, including a real-hook test that injects F24 with and without the tag.
- End-to-end check on the real app (UI Automation driving Start/Resume/Stop, injected mouse move): Running → Paused (no heartbeats while paused) → Running → Stopped, all logged.

Known gaps / notes
- Esc Esc only counts *human* Esc. The kill switch end-to-end was verified by unit tests and the hook test, not by a scripted run (injecting Esc during dev runs could hit the wrong window). Try it by hand: `dotnet run --project src/Skywin.App`, Start, press Esc twice.
- `LowLevelInputHook` swallows exceptions thrown by subscribers so the safety stream can't die; nothing reports them yet.
- Tray icon uses the stock shield icon; real icon later.

Next step (M2 perception)
1. Add `src/Skywin.Perception` (net10.0-windows) with FlaUI.UIA3.
2. `UiaSnapshot`: foreground window → compact text tree (id, role, name, value, state, bounds), with a token budget and a stable per-element id.
3. Focus / structure-changed event subscription that produces diffs.
4. Windows.Graphics.Capture frame grabber + perceptual-diff gate.
5. `bench/` timing harness: snapshot latency for Notepad, Explorer, Edge, Settings; record numbers here.
