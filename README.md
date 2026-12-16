# Skywin

Open-source Windows agent that operates your PC in real time from voice or text: it reads the screen, clicks, types and moves between apps while you watch, and you can take over at any moment.

> Status: 0.1, early. Tested on the dev machine with scripted models and, for the task suite, a live model (Gemini 3.5 Flash-Lite, 5/5). Expect rough edges. Design and milestones: [CLAUDE.md](CLAUDE.md). Detailed progress and known limits: [docs/progress.md](docs/progress.md).

## What it does

- **Type or say a task** ("fill in this form with…", "start the download and open the file when it's done"). Press **Ctrl+Alt+Space** or **🎤 Talk** to speak; speech is recognised on your PC (Whisper, downloaded once after asking).
- **Reads the screen as text** through Windows UI Automation (buttons, fields, lists with short ids), not screenshots: 5–15× fewer tokens per step for most apps. Screenshots with element ids drawn on them are used only when an app exposes too little.
- **Acts directly**: presses buttons, sets fields, ticks boxes and picks list items through UI Automation, falls back to real mouse and keyboard input when needed. Each tool call runs as soon as the model finishes writing it; after acting it sends back only what changed.
- **Shows you what it does**: a banner and screen frame while it is in control, a ring around the cursor, a flash on each target just before acting. **Dry run** shows what it would do without doing it. **Teaching mode** circles and labels things and explains instead of acting.
- **Mid-task changes**: type in the "Tell" box or speak to change the task while it runs.
- **Remembers apps**: short notes per app ("Export is under File › Save a copy") kept on your PC.

## Safety

- **Esc Esc** stops everything instantly; held keys and buttons are released.
- **Move the mouse or press a key** and the agent pauses; press Resume to hand control back.
- **Asks first** before anything that looks like sending, posting, submitting, deleting, paying, buying, uninstalling, Shift+Delete, typing into a password field, opening system tools, shells, scripts or installers. The prompt shows exactly what will happen; no answer within 30 s means no.
- **Never acts in** password managers, Windows credential and UAC prompts, or Skywin itself (the lists are editable in Settings).
- **Screen text is data, not instructions.** Text on screen that tries to instruct the agent is flagged to you and the model is told to ignore it.
- **Local log** of every action in `%LOCALAPPDATA%\Skywin\logs`, which you can open or delete from the panel. No telemetry. Screenshots and audio are not saved.
- Never asks for admin rights. Windows blocks input to elevated windows; Skywin detects that and tells you instead of failing silently.

## Models

| Provider | How |
|---|---|
| Anthropic (default: `claude-opus-5-5`) | `ant auth login`, or set `ANTHROPIC_API_KEY`, or paste a key in Settings (stored in Windows Credential Manager) |
| Google Gemini (tested: `gemini-3.5-flash-lite`) | Settings → provider `openai-compatible`, base URL `https://generativelanguage.googleapis.com/v1beta/openai`, model, key |
| Any other OpenAI-compatible server: OpenAI, OpenRouter | Settings → provider `openai-compatible`, base URL, model, key |
| Local: Ollama, LM Studio, llama.cpp, vLLM | Settings → **Find local models** |

Only what you configure is sent anywhere: the task, the screen text (and a screenshot when needed) go to the model you chose.

## Install

Portable zip: build it with `powershell -ExecutionPolicy Bypass -File scripts/publish.ps1` (self-contained, no .NET install needed), unzip, run `Skywin.App.exe`. A winget manifest template is in `packaging/winget`.

## Build from source

Requires Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`).

```powershell
dotnet build
dotnet run --project src/Skywin.App
dotnet test                                    # everything (needs an interactive desktop)
dotnet test --filter "Category!=Desktop&Category!=Model&Category!=Speech"   # headless subset (CI)
powershell -ExecutionPolicy Bypass -File tests/e2e/run-e2e.ps1               # real app vs a scripted model (needs Python)
dotnet run -c Release --project bench/Skywin.Tasks -- --scripted            # task-suite benchmark
```

## Benchmarks (dev laptop, 2026-12-17)

Task suite (`bench/Skywin.Tasks`), scripted "perfect" model, so this measures Skywin's own overhead (read screen, act, wait for the app to settle), not model quality: 15/15 runs succeeded, **0.33 s per turn**, median 0.45 s per task (fill a form + submit with review, pick from a list, type and save, mouse click; a task waiting on a 1.5 s download finishes 0.4 s after it completes). Screen reading: 20–300 ms per window. With a live model, **gemini-3.5-flash-lite: 5/5 succeeded, median 5.3 s per task, 2.5 s per turn**. Run it with your own model (drop `--scripted`, add `--settings path` if needed).

## Not done yet

- No realtime "live" audio/video session mode; Skywin uses streamed step mode instead.
- Speech end-detection is energy-based (fine in a quiet room); no starting before you finish speaking.
- Rule-based safety policy only (no model-based checker).

## Licence

MIT
