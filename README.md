# Skywin

Open-source Windows agent that operates your PC in real time from voice or text: it reads the screen, clicks, types and moves between apps while you watch, and you can take over at any moment.

> Status: 0.5.0, early. Tested on the dev machine with scripted models, step mode with Gemini 3.5 Flash-Lite (5/5) and live mode with Gemini Live (5/5 typed). Expect rough edges. Design and milestones: [CLAUDE.md](CLAUDE.md). Detailed progress and known limits: [docs/progress.md](docs/progress.md).

## What it does

- **Live mode** (**● Live**): talk to Skywin and it acts while you are still speaking, and answers out loud. Your voice and the screen (about one frame a second, more when it changes) stream to Gemini Live; tool calls come back and run through the same safety layer. Needs a Gemini API key (free tier works).
- **Type or say a task** ("fill in this form with…", "start the download and open the file when it's done"). Press **Ctrl+Alt+Space** or **🎤 Talk** to speak; speech is recognised on your PC (Whisper, downloaded once after asking).
- **Finds things like eyes do**: "click Sam's profile" looks at the window you're working in first (its accessibility text and its pixels, via the OCR built into Windows), then the other visible windows, and clicks what the label belongs to (the profile card, not the rename box). If the same words appear in several places it asks which one instead of guessing.
- **Uses the app you name**: say Chrome and it starts Chrome, never Edge or your default browser; links open there too. "Open Chrome as sam.work" opens that profile directly, matching the profile name, account name or email locally on your PC.
- **Reads whole pages and counts exactly**: "how many times did he say *tech* in the latest video" opens the video's transcript and counts the word exactly (off-screen parts included, typed search text excluded) instead of letting the model guess. It also notices what's just below the fold (video titles under their thumbnails) and scrolls to things it can't see yet.
- **Bookmarks and private windows**: "open a private window and go to one of my bookmarks" reads your bookmarks locally and opens one in a private/incognito window.
- **Reads the screen as text** through Windows UI Automation (buttons, fields, lists with short ids), not screenshots: 5–15× fewer tokens per step for most apps. Screenshots with element ids drawn on them are used only when an app exposes too little.
- **Acts directly**: presses buttons, sets fields, ticks boxes and picks list items through UI Automation, falls back to real mouse and keyboard input when needed. Each tool call runs as soon as the model finishes writing it; after acting it sends back only what changed.
- **Stays out of the way**: the panel minimises when you switch to another window, and when it sits over something Skywin needs to click (turn off in Settings).
- **Shows you what it does**: a banner and screen frame while it is in control, a ring around the cursor, a flash on each target just before acting. **Dry run** shows what it would do without doing it. **Teaching mode** circles and labels things and explains instead of acting.
- **Mid-task changes**: type in the "Tell" box or speak to change the task while it runs. In live mode, **🔇 Mute mic** (or Ctrl+Alt+Space) stops listening so you can type instead.
- **Answers on screen**: replies and answers appear in a card on top of everything, which you can select, copy and close with ×. Ask for colours ("white text on navy") and they stay for later cards. The model can also put a note next to a button, or a list in the middle of the screen (`show_text`).
- **On-screen controls**: a small bar under the banner has Pause/Resume and Stop, so you don't need the panel. While Skywin works, clicks pass through the bar; move the mouse and Skywin pauses, and the buttons become clickable.
- **Ctrl+Alt+Enter** opens the panel with the cursor in the task box (or, during a task, in the Tell box).
- **Custom instructions** (Settings): standing preferences sent with every task, e.g. "save files to Documents\Work" or "use Brave unless I say otherwise". They never override the safety rules.
- **Action speed** (Settings): *deliberate* (visible cursor travel, a pause after each step, easy to follow), *balanced* or *fast*.
- **Live-mode reminders**: live mode keeps listening and using your Gemini quota, so every 15 minutes Skywin shows how long it has been on.
- **Draws to explain**: circles, boxes, highlights, arrows between two things, lines, numbered steps and labels in several colours. In teaching mode, or whenever you ask "show me where…" or "how do I…", it points things out instead of doing them.
- **MCP server** (`Skywin.Mcp.exe`): lets Claude Code, Codex or any MCP client operate Windows through Skywin's screen reading, actions and safety layer: `claude mcp add skywin -- "C:\path\to\Skywin.Mcp.exe"`. You approve the client on screen first, and again after taking over or stopping. This is also how to use **Claude through your Claude Code plan** (no API key): ask Claude Code "use skywin to …". It works on the window behind the terminal.
- **Remembers apps**: short notes per app ("Export is under File › Save a copy") kept on your PC.

## Safety

- **Esc Esc** (twice within a second) stops everything instantly, as does **Stop** on the on-screen bar; held keys and buttons are released.
- **Move the mouse or press a key** and the agent pauses; press Resume to hand control back.
- **Asks first** before anything that looks like sending, posting, submitting, deleting, paying, buying, uninstalling, Shift+Delete, typing into a password field, opening system tools, shells, scripts or installers. The prompt appears right next to the thing it would click, with the target outlined, and shows exactly what will happen; no answer within 30 s means no.
- **Checks the target is still there** just before acting: if an element moved it follows it, if it is gone, or the pixels under a coordinate click changed since the model looked, the action is refused and the model looks again.
- **Never acts in** password managers, Windows credential and UAC prompts, or Skywin itself (the lists are editable in Settings).
- **Screen text is data, not instructions.** Text on screen that tries to instruct the agent is flagged to you and the model is told to ignore it.
- **Local log** of every action in `%LOCALAPPDATA%\Skywin\logs`, which you can open or delete from the panel. No telemetry. Screenshots and audio are not saved.
- Never asks for admin rights. Windows blocks input to elevated windows; Skywin detects that and tells you instead of failing silently.

## Models

| Provider | How |
|---|---|
| Anthropic (default: `claude-opus-5-5`, effort medium) | `ant auth login`, or set `ANTHROPIC_API_KEY`, or paste a Claude Console API key in Settings (stored in Windows Credential Manager). Billed per use; a Claude Code / claude.ai plan can't be used here (use the MCP server for that) |
| Gemini Live, for live mode (default `gemini-3.8-live`) | Settings → Live mode → Gemini API key (or set `GEMINI_API_KEY`) |
| Google Gemini, step mode (tested: `gemini-3.5-flash-lite`) | Settings → provider `openai-compatible`, base URL `https://generativelanguage.googleapis.com/v1beta/openai`, model, key |
| Any other OpenAI-compatible server: OpenAI, OpenRouter | Settings → provider `openai-compatible`, base URL, model, key |
| Local: Ollama, LM Studio, llama.cpp, vLLM | Settings → **Find local models** |

Only what you configure is sent anywhere: the task, the screen text (and a screenshot when needed) go to the model you chose.

## Install

Portable zip: build it with `powershell -ExecutionPolicy Bypass -File scripts/publish.ps1` (self-contained, no .NET install needed), unzip, run `Skywin.App.exe` (the panel) or register `Skywin.Mcp.exe` with an MCP client. A winget manifest template is in `packaging/winget`.

## Build from source

Requires Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`).

```powershell
dotnet build
dotnet run --project src/Skywin.App
dotnet test                                    # everything (needs an interactive desktop)
dotnet test --filter "Category!=Desktop&Category!=Model&Category!=Speech"   # headless subset (CI)
powershell -ExecutionPolicy Bypass -File tests/e2e/run-e2e.ps1               # real app vs a scripted model (needs Python)
dotnet run -c Release --project bench/Skywin.Tasks -- --scripted            # task-suite benchmark
dotnet run -c Release --project bench/Skywin.Tasks -- --live [--voice]      # same tasks in live mode (Gemini Live)
```

## Benchmarks (dev laptop, 2026-12-17/18)

Task suite (`bench/Skywin.Tasks`), scripted "perfect" model, so this measures Skywin's own overhead (read screen, act, wait for the app to settle), not model quality: 15/15 runs succeeded, **0.33 s per turn**, median 0.45 s per task (fill a form + submit with review, pick from a list, type and save, mouse click; a task waiting on a 1.5 s download finishes 0.4 s after it completes). Screen reading: 20–300 ms per window; opening Gmail or YouTube in a cold Chrome, File Explorer, Camera, Settings: first read 0.1–0.5 s while still loading. Slow or busy apps get up to 60 s per read (Settings) before Skywin falls back to a screenshot. With a live model, **gemini-3.5-flash-lite: 5/5 succeeded, median 5.3 s per task, 2.5 s per turn**. Run it with your own model (drop `--scripted`, add `--settings path` if needed).

Live mode (`--live`, gemini-3.8-live, free tier): typed requests **5/5, median 1.1 s from request to done** (first action ~0.6 s after the request). Spoken requests (a Windows voice streamed as microphone audio): when the model responds it finishes 0.6–1.9 s after the sentence ends, but the model sometimes stays silent after a clear request; Skywin nudges it once after 2.5 s of silence.

## Not done yet

- Live mode needs Gemini (no local or other realtime provider yet), and is half-duplex by default: the mic is muted while Skywin talks (turn the echo guard off in Settings when using headphones).
- Step-mode speech end-detection is energy-based (fine in a quiet room).
- Rule-based safety policy only (no model-based checker).

## Licence

MIT
