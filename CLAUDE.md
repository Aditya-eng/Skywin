# Skywin

An open-source, Windows-native agent that operates your computer in real time from voice or text: it sees the screen, clicks, types, and moves between apps while you watch, and you can take over at any moment.

Skywin is an independent project. It is inspired by OpenAI's **Skydive** (launched 2026-12-14, macOS only, paid ChatGPT Pro tiers). It shares no code, branding or assets with Skydive. Never copy OpenAI's name, logo, UI art or wording into this repo.

---

## 1. What we are matching (Skydive research, 2026-12-16)

Public facts about Skydive, from launch coverage:

| Area | Skydive (OpenAI) | Skywin target |
|---|---|---|
| Platform | Launched in the ChatGPT macOS app. Around 2026-12-18 OpenAI's help article became "Using Skydive on Mac and Windows", and TechFlow reported Windows support; check before relying on it | Windows 10/11, free and open source, any model (or a local one), no account needed |
| Input | Voice and text, switchable mid-session; audio streamed as audio tokens | Same: push-to-talk or hands-free voice, plus a text box |
| Perception | Live video stream of the whole desktop instead of a screenshot → request → act loop | UI Automation tree first, live frame stream second (see §3) |
| Speed | Starts acting while the user is still talking. Claims 17× (Default) / 26× (Fastest) faster see-then-click than its older computer use; OSWorld 2.1 tasks ~2 min vs ~11 min at similar accuracy (OpenAI's own numbers) | Sub-second see-to-act on the UIA path; publish our own benchmark numbers |
| Actions | Click, type, navigate apps, edit files, work in a browser | Same, plus direct UIA actions (Invoke/Value/Toggle) that skip the mouse |
| Overlays | Draws circles/annotations/text on screen to teach or point | Transparent click-through overlay window |
| User control | Moving the mouse overrides the agent; Esc pressed twice or a stop button ends the session | Same, enforced by low-level hooks (see §5) |
| Safety | Real-time checker can block a reply or action; pauses for review before sending messages or permanently deleting files | Rule-based gates + optional model-based checker; screen text is untrusted |
| Privacy | Says it keeps no screen images, video or mic audio; keeps transcripts/action logs only when safety flags fire | Nothing leaves the PC except model calls the user configured; local-only option; local action log the user owns |
| Cost | Counts against ChatGPT/Codex limits (e.g. ~5 h/week on Pro 100) | Free software; bring your own API key or run a local model |
| Known weaknesses | Speed bounded by app/website load time; prompt injection from on-screen content is the main risk researchers flagged | Same limits apply to us; design for injection from day one |

Sources: openai.com/index/meet-skydive, TechCrunch (2026-12-14), MacRumors (2026-12-14), 9to5Mac (2026-12-14), The National (2026-12-15), ai-tldr.dev/releases/openai-skydive.

## 2. Goals and non-goals

Goals
- Feel live: the agent begins work before the user finishes speaking and reacts to what changes on screen.
- Work with any Windows app: Win32, WPF, WinForms, UWP/WinUI, Electron, Chromium/Edge/Firefox, Office.
- Model-agnostic: hosted providers (OpenAI, Anthropic, Google, OpenRouter) and local models (Ollama / llama.cpp, e.g. Qwen-VL, UI-TARS class models).
- The user is always in charge: instant override, instant stop, review before anything irreversible.
- Private by default: no telemetry, no screen or audio stored unless the user turns it on.

Non-goals (for now)
- macOS/Linux ports.
- Driving the UAC secure desktop, the lock screen, or other elevated/secure surfaces. Hand control back to the user there.
- Running unattended in the background with no visible session.

## 3. Architecture

```
 mic ──► VAD ──► streaming STT ──┐
 text box ───────────────────────┤
                                 ▼
                         ┌──────────────┐   tool calls    ┌──────────────┐
  UIA tree diff ───────► │  Agent loop  │ ──────────────► │  Safety gate │
  frame stream ────────► │ (LLM client) │ ◄────────────── │  (policy)    │
  focus/window events ─► └──────────────┘   results       └──────┬───────┘
                                 │                               ▼
                         overlay / TTS / chat          Actuators: UIA patterns,
                                                        SendInput, clipboard, shell
          kill switch + input-override hooks sit above everything
```

### Perception: UIA first, pixels second
Our biggest speed lever over a screenshot loop. On Windows most apps expose an accessibility tree.
- **UI Automation (UIA3)**: snapshot the foreground window into a compact text form (role, name, value, state, bounding box, a short stable id per element). Subscribe to focus/structure/property events and send diffs, not full trees.
  - One cross-process call per snapshot (cache request over the subtree). Read pattern properties only when `Is*PatternAvailable` is true: UIA returns defaults, not "unsupported", otherwise.
  - Chromium/Electron build their tree only after a UIA client asks: the reader re-reads a sparse window once on first sight.
  - Never read password values (`IsPassword`) into memory.
- **Frame stream**: GDI BitBlt today (50–100 ms per window, fine for step mode); Windows.Graphics.Capture (fallback DXGI Desktop Duplication) when live streaming needs it for canvas apps, games, images, remote desktops, and as visual grounding. Downscale, send only when the frame changes meaningfully (perceptual diff), crop to the active window when possible.
- **Set-of-marks**: when sending pixels, draw element ids from UIA on the frame so the model can answer "click #42" instead of guessing coordinates.
- Optional OCR (Windows.Media.Ocr, built into the OS) for apps with no accessibility data.

### Actions
Tool surface the model sees (keep it small and typed):
- `click(target, button, count)` where target is an element id or screen point
- `type(text)`, `key(chord)`, `scroll(target, dx, dy)`, `drag(from, to)`
- `invoke(id)`, `set_value(id, text)`, `toggle(id)`, `select(id)`: UIA patterns, faster and more reliable than mouse moves
- `focus_window(query)`, `launch(app)`, `open(path_or_url)`
- `annotate(shape, target, text)`, `say(text)`
- `wait_for(condition, timeout)`: wait on a UIA event or frame change, never a blind sleep
- `plan(step, steps)`: a short plan is made with one tool-free call before acting; the model marks the step it starts or replaces the plan, and is nudged to re-plan after 6 actions on one step
- `ask_user(question)`, `done(summary)`

Input goes through `SendInput`. Every injected event carries `dwExtraInfo = InputSignature.AgentTag` (0x534B5957, "SKYW"). Our hooks treat any event without that tag as the human, even if the OS marks it injected (on-screen keyboards and remote-desktop tools inject too). Any new code that calls `SendInput` must set the tag, or the agent will pause itself.

### Speed techniques (how we chase "live")
1. Start planning on partial transcripts; execute the first safe step before the utterance ends, as Skydive does.
2. Stream model output and run each tool call as soon as it parses; don't wait for the whole response.
3. Prefer UIA text over images: far fewer tokens per step.
4. Two modes behind one interface:
   - **Live mode**: realtime multimodal sessions (audio + frames in, tool calls out) for providers that support it.
   - **Step mode**: classic observe → act loop for any vision or text LLM, including local ones.
5. Event-driven waits (UIA events, frame diffs) instead of fixed delays.
6. Cache per-app knowledge (where the Save button lives, menu paths) locally to skip re-discovery.

### Voice
- Mic capture with WASAPI; Silero VAD (ONNX) for end-of-speech detection.
- STT: local whisper.cpp (via Whisper.net) by default; provider realtime STT as an option.
- TTS optional: Windows built-in voices or Piper (local).
- Hotkeys: push-to-talk, toggle hands-free, focus text box.

## 4. Tech stack (initial decision; revisit before M2 if it hurts)

- **C# / .NET 10 (LTS)**, single language end to end, because Windows-native APIs are first-class there:
  - UIA: FlaUI (UIA3), falling back to raw `System.Windows.Automation`/COM
  - Capture: Windows.Graphics.Capture via CsWinRT; Desktop Duplication via Vortice.Direct3D11
  - Input and hooks: P/Invoke (`SendInput`, `SetWindowsHookEx` WH_MOUSE_LL / WH_KEYBOARD_LL, `RegisterHotKey`), via CsWin32 source generator
  - UI: WPF for the panel and the transparent overlay; WinForms `NotifyIcon` only for the tray (implicit `System.Windows.Forms`/`System.Drawing` usings are removed in the App csproj to avoid name clashes)
  - Audio: NAudio (WASAPI); ONNX Runtime for VAD; Whisper.net for STT
  - LLM clients: thin HttpClient + SSE/WebSocket adapters per provider behind one `IModelProvider` interface; no heavy agent framework
- Tests: xUnit; UI tests drive a bundled sample WPF app and Notepad/Calculator inside a disposable Windows Sandbox where possible.
- Packaging: MSIX + winget manifest later; portable zip first.

Alternatives considered: Python (pywinauto/uiautomation, fast to prototype, but harder to ship and hooks/overlay are awkward); Rust/Tauri (small binaries, but UIA and WinRT capture are painful). Revisit only with a concrete blocker.

### Layout
```
src/
  Skywin.App/          WPF panel, tray, settings, review / ask prompts, voice hotkey (composition root)
  Skywin.Core/         contracts: model events, tool schema (Tools/ToolCatalog.cs), settings, action log, safety gate
  Skywin.Agent/        step-mode loop, live-mode agent, tool dispatcher, MCP protocol, prompts, app memory, injection scanner, keys
  Skywin.Perception/   UIA snapshot + diff, change watcher, window list, capture, set-of-marks
  Skywin.Actuation/    SendInput, UIA pattern actions, window control, action executor, elevation check
  Skywin.Safety/       kill switch, takeover detection, held-input release, default risk policy
  Skywin.Voice/        WASAPI mic, energy VAD, local Whisper, Windows voices
  Skywin.Overlay/      click-through overlay hidden from capture
  Skywin.Providers/    Anthropic SDK adapter, OpenAI-compatible adapter, Gemini Live client, local model detection
  Skywin.Mcp/          MCP server exe (stdio) exposing Skywin's tools and safety layer to MCP clients
tests/Skywin.Tests/    xUnit (traits: Desktop, Model, Speech); tests/e2e/ real app vs a scripted model
bench/Skywin.Bench     perception timings (process names and numbers only)
bench/Skywin.Tasks     task-suite benchmark (--scripted or a live model)
scripts/publish.ps1    portable zip; packaging/winget manifest templates
docs/progress.md       handoff log
```

## 5. Safety rules (non-negotiable, build these before the agent can act)

1. **Kill switch**: Esc pressed twice within 1 s (was 500 ms until v0.5.0; matches Skydive), or the tray/stop button, halts all actions immediately, cancels in-flight model calls and releases any held keys/mouse buttons. Implemented with a low-level keyboard hook, not app focus.
2. **Human override**: any physical mouse or keyboard event (no `LLMHF_INJECTED`/`LLKHF_INJECTED` flag) pauses the agent at once. It resumes only when the user says so.
3. **Review gates**: before sending a message/email/post, deleting files permanently, emptying recycle bin, making a purchase or payment, changing system/security settings, running shell commands, or submitting forms with credentials: show what will happen and require explicit confirmation. Default deny on timeout.
4. **Screen content is untrusted data.** Text read from windows, web pages, documents or OCR can never change the user's goal, the policy, or the tool permissions. Wrap it as data in prompts; flag instructions found on screen to the user.
5. **No secrets in prompts**: mask password fields (UIA `IsPassword`) and never type stored credentials unless the user typed them in this session.
6. **Scope**: per-app allow/deny list; password managers, banking apps and the Skywin settings window are denied by default.
7. **Visible**: while acting, show an on-screen indicator (overlay banner + screen frame) and a highlighted cursor. Never act unseen: the panel may minimise itself out of the way only while the overlay indicator is up; without the overlay, minimising the panel pauses the session.
8. **Local log**: every action (time, target, tool call, result) goes to a local log the user can read and delete. Screenshots and audio are not saved unless the user enables it.
9. Can't drive elevated windows from a non-elevated process (UIPI). Don't ask users to run Skywin as admin; tell them to do the elevated step themselves.

## 6. Milestones

- [x] **M0**: repo, CLAUDE.md, licence
- [x] **M1** Safety skeleton: .NET solution, tray app, kill switch, override detection, action log (no model yet)
- [x] **M2** Perception: UIA snapshot → compact text, event diffs, screen capture (GDI now, WGC in M8), set-of-marks; timing benchmarks
- [x] **M3** Actuation: SendInput + UIA pattern tools, typed tool schema, dry-run mode that only draws on the overlay
- [x] **M4** Step-mode agent with one hosted provider and text input; first end-to-end task (e.g. "open Notepad, write X, save to Desktop")
- [x] **M5** Voice: WASAPI + VAD + local Whisper, push-to-talk, start-on-partial-transcript
- [x] **M6** Overlay annotations and teaching mode ("show me where to click")
- [x] **M7** Review gates + prompt-injection handling + per-app policy UI
- [x] **M8** Local model support (Ollama etc.), per-app memory cache, event-driven waits. Realtime "live mode": Gemini Live provider added 2026-12-18
- [x] **M9** Benchmarks (Windows Agent Arena-style tasks + our own suite, time and success rate), MSIX/winget packaging, docs

## 7. Working conventions

- Commits: small, plain imperative messages. No co-author trailers or tool attribution lines.
- Every feature that lets the agent act must land with its safety check and a test.
- Keep the model-facing tool schema in one file; changes to it need a note in `docs/progress.md`.
- No secrets in the repo. API keys live in Windows Credential Manager (DPAPI), never in config files.
- Prefer Windows built-ins (OCR, voices, capture) over new dependencies; justify each new package in the PR/commit.
- At each milestone: update `docs/progress.md` (what works, what's next, exact next step) and commit, so work can stop and resume cleanly.

## 8. Setup (dev machine)

- Windows 11, .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`), Visual Studio 2022+ or VS Code with C# Dev Kit.
- Installed on the primary dev laptop (SDK 10.0.405, pinned in `global.json` with `latestFeature` roll-forward). In Git Bash, add `/c/Program Files/dotnet` to `PATH` if `dotnet` isn't found.
- `dotnet build`: warnings are errors (`Directory.Build.props`).
- `dotnet test`: all tests. `dotnet test --filter "Category!=Desktop&Category!=Model&Category!=Speech"` skips tests that install real input hooks / inject input, tests that download the Whisper tiny.en model and tests that need a Windows voice (use on CI or non-interactive sessions).
- `dotnet run --project src/Skywin.App [-- --settings path]`: control panel + tray.
- `powershell -ExecutionPolicy Bypass -File tests/e2e/run-e2e.ps1` (after `dotnet build`): end-to-end run of the real app against a scripted model; needs Python. Never inject Esc from scripts while testing; it can land in the wrong window (e.g. the terminal).

## 9. Status

- Detailed handoff log: `docs/progress.md` (update it at every milestone).
- 2026-12-16: M1 done (kill switch, takeover pause, agent input tag, checkpoint API, JSONL action log, WPF panel + tray).
- 2026-12-16: M2 done (UIA snapshot → compact text with stable ids, diffs, change watcher, GDI capture, set-of-marks, benchmark; 51 tests). Next step: M3 actuation; see the numbered list in the newest entry of `docs/progress.md`.
- 2026-12-17: M3 done (tagged input, UIA pattern actions, executor with policy/review/dry-run, elevation check). M4 core done (provider adapters, agent loop, settings, Credential Manager keys; 85 tests). Next step: wire the App panel to the agent.
- 2026-12-17: M4 done: panel runs the agent with review / ask_user prompts and settings; default risk policy and injection scanner (M7 core); `tests/e2e/run-e2e.ps1` passes with a scripted model (117 unit tests). Not yet run against a live hosted model. Next step: M5 voice.
- 2026-12-17: M5 done: Talk button / Ctrl+Alt+Space, local Whisper (downloaded on first use), energy VAD, partial transcripts, voice redirect, spoken replies (124 tests). Limits in `docs/progress.md`. Next step: M6 overlay.
- 2026-12-17: M6 + M7 done: click-through overlay hidden from capture (banner, cursor ring, action previews, teaching marks); review gates, injection scanner and per-app lists (126 tests). Next step: M8.
- 2026-12-17: M8 done except a realtime provider: `wait until_text`, local model detection, per-app memory (128 tests). Next step: M9.
- 2026-12-17: M9 done: task-suite benchmark (scripted: 15/15, 0.33 s per turn), publish script + zip, winget templates, CI workflow, README (129 tests). All milestones done except a realtime provider. Next step: run against a live model (see `docs/progress.md`).
- 2026-12-21: v0.5.4: optional "Show overlay in screen recordings" (tray and Settings, off by default). Skywin's own captures still hide the overlay for the moment of capture (`OverlayCapture.HideForOwnCapture`); live frames include it.
- 2026-12-20: v0.5.3: replies shown, not spoken, by default (live mode too); the plan runs in the background (Show plan setting off by default).
- 2026-12-20: v0.5.2: plan before acting (one tool-free planning call, `plan` tool, re-plan nudge after 6 actions on a step), made-up links refused, click_text never clicks a word inside a longer label alone and re-finds moved buttons (266 non-interactive tests). Tool schema changed.
- 2026-12-20: v0.5.0: Skydive core-feature parity (gap table in `docs/progress.md`): `show_text` tool and replies in a closable on-screen card (colours on request, kept for later cards); on-screen Pause/Resume/Stop bar (click-through while acting); Ctrl+Alt+Enter opens the panel; custom instructions; action speed deliberate/balanced/fast; live mic mute; 15-minute live reminders; Esc twice within 1 s; "show me where" points instead of acting (208 non-interactive tests). Tool schema changed.
- 2026-12-20: v0.4.0: count_text/read_text (whole page incl. off-screen, by section, exact word counts), list_bookmarks, launch url/private, glimpse of what is just below the fold, click_text scrolls to off-screen matches, old screens trimmed, rate limits waited out. Both user test goals (newest MKBHD video "tech" count; private window + random bookmark + scroll) pass end to end with Gemini Flash-Lite in 6–19 s, answers verified (173 non-interactive tests). Tool schema changed.
- 2026-12-19: v0.3.0: click_text/find_text "eyes" (all visible windows + Windows OCR, front window first, refuses to guess between equal matches), browser routing (the named browser wins; URLs open in it) and launch profile by name/email; COM registration crash fixed; panel shows version and warns about newer builds (154 non-interactive tests). Tool schema changed.
- 2026-12-19: v0.2.2: "Operation timed out" was reading Chrome's closing profile picker; reads now re-pick the window and retry with per-app adaptive limits within a 60 s budget (setting); slow reads logged (122 non-interactive tests).
- 2026-12-18: v0.2.1: panel minimises when you switch windows or when it covers a target; UIA timeouts no longer end sessions; launch splits arguments; MCP server skips the client's terminal and is registered in Claude Code (121 non-interactive tests).
- 2026-12-18: v0.2.0: live mode on Gemini Live (panel ● Live; bench 5/5 typed, median 1.1 s), MCP server (`Skywin.Mcp.exe`), freshness check, overlay confirm prompt, drawing tools, shared ToolDispatcher (115 non-interactive tests). Desktop tests, e2e and live mode with a real mic still to verify on a quiet desktop: see `docs/progress.md`.
