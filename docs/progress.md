# Progress log

Handoff notes so work can stop and resume cleanly. Newest first.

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
