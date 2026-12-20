<p align="center">
  <img src="docs/assets/logo.svg" alt="Skywin" width="120" />
</p>

<h1 align="center">Skywin</h1>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Aditya-eng/Skywin?style=flat" alt="License: MIT" /></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4?style=flat" alt="Platform: Windows 10 | 11" />
  <a href="https://github.com/Aditya-eng/Skywin/releases/latest"><img src="https://img.shields.io/github/v/release/Aditya-eng/Skywin?style=flat&sort=semver" alt="Latest release" /></a>
  <a href="https://github.com/Aditya-eng/Skywin/releases"><img src="https://img.shields.io/github/downloads/Aditya-eng/Skywin/total?style=flat&color=blue" alt="Downloads" /></a>
  <a href="https://github.com/Aditya-eng/Skywin/stargazers"><img src="https://img.shields.io/github/stars/Aditya-eng/Skywin?style=flat" alt="GitHub stars" /></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat" alt=".NET 10" />
</p>

<p align="center">
  <b>The free, open-source alternative to OpenAI Skydive, built for Windows.</b><br/>
  Talk or type, and Skywin uses your PC for you: it sees the screen, clicks, types and moves between apps while you watch.<br/>
  It works with any model, including local ones that keep everything on your PC.
</p>

<p align="center">
  <a href="https://github.com/Aditya-eng/Skywin/releases/latest">Download</a> &middot;
  <a href="#features">Features</a> &middot;
  <a href="#skywin-vs-skydive">Skywin vs Skydive</a> &middot;
  <a href="#models">Models</a> &middot;
  <a href="#faq">FAQ</a> &middot;
  <a href="CHANGELOG.md">Changelog</a> &middot;
  <a href="docs/progress.md">Dev log</a>
</p>

---

Skywin is a desktop agent for Windows 10 and 11. Tell it what you want ("open my latest unread email and summarise it", "fill this form with my address", "open the newest MKBHD video and tell me how many times he says *tech*") and it does the work in your real apps while you watch. Move the mouse and it pauses at once; press Esc twice and it stops. It reads the screen through Windows' accessibility layer instead of only taking screenshots, so it is fast and cheap to run. It asks before anything risky, such as sending, deleting or paying.

No account, no subscription, no telemetry. It is set up for **Google Gemini out of the box**: paste a free key and go. You can switch to your own Claude or OpenAI key, or to a local model through Ollama or LM Studio, in which case nothing leaves your PC.

> **Status: 0.5.4, early.** It works daily on the developer's machine and is tested end to end with real models (see [Benchmarks](#benchmarks)). Expect rough edges and please [report them](https://github.com/Aditya-eng/Skywin/issues).

## Contents

[Download](#download) · [Why Skywin](#why-skywin) · [Features](#features) · [Screenshots](#screenshots) · [Skywin vs Skydive](#skywin-vs-skydive) · [Free vs paid](#free-vs-paid) · [Models](#models) · [Things to try](#things-to-try) · [Safety](#safety) · [Build from source](#build-from-source) · [How it works](#how-it-works) · [Tech stack](#tech-stack) · [Benchmarks](#benchmarks) · [Roadmap](#roadmap) · [FAQ](#faq) · [Contributing](#contributing) · [License](#license)

## Download

| Platform | Download | Notes |
| --- | --- | --- |
| Windows 10 / 11 (x64) | [**Skywin-0.5.4-win-x64.zip**](https://github.com/Aditya-eng/Skywin/releases/download/v0.5.4/Skywin-0.5.4-win-x64.zip) | Portable and self-contained: no installer, no .NET needed (~100 MB) |
| All versions | [Releases page](https://github.com/Aditya-eng/Skywin/releases) | Each release lists its changes and the zip's SHA-256 |
| From source | [Build from source](#build-from-source) | .NET 10 SDK |

**First run**

1. Unzip anywhere (e.g. `Documents\Skywin`) and run **`Skywin.App.exe`**. The panel opens in the bottom-right corner, with an icon in the tray.
2. Windows SmartScreen may say "Windows protected your PC", because the build is not code-signed yet. Click **More info → Run anyway**, or build it yourself from source.
3. Open **Settings** and paste a free **Gemini API key** from [aistudio.google.com](https://aistudio.google.com/). Gemini 3.5 Flash-Lite is the default model, and the same key also powers live voice mode. Optionally pick another model (see [Models](#models)):
   - **Fully local:** click **Find local models** with Ollama or LM Studio running.
   - **Claude:** provider `anthropic`, then `ant auth login` or paste an Anthropic API key.
4. Type a task and press **Start**, press **Ctrl+Alt+Space** to say it, or press **● Live** to talk to it continuously.

API keys are stored in Windows Credential Manager (encrypted with your Windows login), never in files.

## Why Skywin

- **Free and open source (MIT).** No subscription and no hours-per-week allowance. Read the code, change it, ship it.
- **Any model, including local ones.** Claude, Gemini, GPT, OpenRouter, or a local Qwen/Llama/Gemma through Ollama, LM Studio, llama.cpp or vLLM. Switch any time in Settings.
- **Private by default.** Nothing goes anywhere except the model calls you set up. With a local model, nothing leaves your PC at all. There is no telemetry, and screenshots and audio are not saved.
- **Sends less of your screen.** Skywin reads the window it is working in as text (buttons, fields, links). It does not stream your whole desktop, including other windows and monitors, to a cloud service.
- **Made for Windows.** It uses Windows UI Automation, the accessibility layer screen readers use, to press buttons, fill fields and tick boxes directly. That is faster and more reliable than moving a mouse over pixels.
- **Stricter about risky actions.** Sending, deleting, paying, installing and running commands wait for your **Allow**. No answer within 30 s means no. You can block apps entirely or require approval for every action in them.
- **Free to run, too.** The default model is Gemini 3.5 Flash-Lite on Google's free tier. The two test tasks in [Things to try](#things-to-try) take 6–19 s with it.

## Features

### Talk or type
- **Live mode** (**● Live**): talk to Skywin and it starts acting while you are still speaking; its answers appear on screen (or out loud, if you turn on spoken replies). Your voice and the screen (about one frame a second, more when it changes) stream to Gemini Live.
- **Push to talk**: press **Ctrl+Alt+Space** or **🎤 Talk**. You can choose the speech recognition in Settings, and nothing needs downloading by default:
  - **Gemini** (the default when you have a Gemini key): uses the same free key, takes about 2 s per sentence, and understands Hindi and other languages. Audio goes to Google.
  - **Windows** built-in recognizer: offline, with no download, but less accurate.
  - **Whisper**: offline and accurate, after a one-time model download (75–466 MB).
- **Type** a task in the panel. **Ctrl+Alt+Enter** opens the panel from anywhere with the cursor in the task box.
- **Change course mid-task**: type in the **Tell** box or speak, and the task adjusts without starting over. In live mode, **🔇 Mute mic** (or Ctrl+Alt+Space) lets you switch to typing.
- **Replies on screen, quietly**: by default Skywin shows its replies as text and never talks. Turn on Settings → "Speak replies out loud" to hear them (Windows' built-in voices, or Gemini's voice in live mode).

### Sees the screen
- **Reads windows as text** through UI Automation: each button, field and link with a short id. That is 5–15× fewer tokens per step than screenshots, so it is faster and cheaper. It falls back to screenshots with element ids drawn on them when an app exposes too little (games, canvases, remote desktops).
- **Finds things like eyes do**: "click Sam's profile" looks in the window you're working in first, using both its accessibility text and its pixels (Windows' built-in OCR), then the other visible windows. It clicks the thing the label belongs to, and asks instead of guessing when the same words appear twice.
- **Sees below the fold**: it notices text just below the visible part of a page (video titles under thumbnails) and scrolls to things it can't see yet.
- **Reads whole pages and counts exactly**: `read_text` and `count_text` read a page, transcript or document including the parts scrolled off screen, by section. Counts are exact, not guessed by the model, and text you typed into a search box is ignored.

### Acts in your apps
- **Plans first, then acts**: before touching anything it makes a short step-by-step plan in the background and works through it in order (Settings → "Show the plan on screen" to watch it; it is always listed in the panel). If a step stops working it makes a new plan instead of clicking around, and a link it never saw (a "remembered" video address) is refused rather than opened.
- **Direct actions**: press buttons, set fields, tick boxes, pick list items, expand menus through UI Automation. It uses real mouse and keyboard input when needed (with tagged input, so it never mistakes itself for you).
- **Uses the app you name**: say Chrome and it opens Chrome, never Edge or your default browser. "Open Chrome as Sam" opens that profile directly, matched by name, account or email on your PC.
- **Browsers**: opens websites directly, in private/incognito windows on request, and can open one of your bookmarks (read locally from your browser's bookmark file).
- **Waits properly**: it waits for the page or dialog to actually change instead of sleeping for a fixed time, and gives slow apps more time automatically.
- **Remembers apps**: short notes per app ("Export is under File › Save a copy") are kept on your PC for next time.

### Shows and teaches
- **Answers on screen**: replies and answers appear in a card on top of everything that you can select, copy and close with ×. Ask for colours ("white text on navy") and they stay for later cards.
- **Draws to explain**: circles, boxes, highlights, arrows, lines, numbered steps and labels in several colours.
- **Teaching mode**, or just asking "show me where…" / "how do I…": it points things out and explains instead of doing them.
- **Dry run**: shows what it would do without doing it.
- **Always visible**: a banner and screen frame while it is in control, a ring around the cursor, and a flash on each target just before acting.
- **Record demos**: the overlay is hidden from screen recordings by default. Turn on "Show overlay in screen recordings" (tray menu or Settings) and OBS, Xbox Game Bar and Snipping Tool capture it. Skywin's own screenshots still leave it out, so the model never reads its own banner or cards.

### You're in charge
- **Move the mouse or press a key** and Skywin pauses instantly. **Esc twice** (within a second) stops everything and releases any held keys and buttons.
- **On-screen controls**: a small bar under the banner with Pause/Resume and Stop, so you never need to find the panel. Clicks pass through it while Skywin works, so Skywin can never press it.
- **Action speed**: *deliberate* (visible cursor travel and a pause after each step, easy to follow), *balanced* or *fast*.
- **Custom instructions**: standing preferences sent with every task ("save files to Documents\Work", "use Brave unless I say otherwise", "reply in Hindi").
- **Gets out of the way**: the panel minimises when you switch windows or when it covers something Skywin needs to click.
- **Live-mode reminders**: every 15 minutes it shows how long live mode has been listening.

### For developers
- **MCP server (coming later)**: the source includes `Skywin.Mcp`, which lets Claude Code, Codex or any MCP client operate Windows through Skywin's tools and safety layer. It is not in the release zip yet; build it with `scripts/publish.ps1 -WithMcp` to try it.
- **Benchmarks** for perception speed and a task suite you can run with any model.
- **Readable code**: one C# solution with small projects (perception, actuation, safety, agent, voice, overlay) and 200+ tests.

## Screenshots

<p align="center">
  <img src="docs/assets/answer-card.png" alt="An answer card on screen, with yellow text on navy as requested" width="420" /><br/>
  <i>An on-screen answer card. Colours follow your request; × closes it.</i>
</p>
<p align="center">
  <img src="docs/assets/control-bar-running.png" alt="The on-screen control bar while Skywin is working" width="300" />
  &nbsp;
  <img src="docs/assets/control-bar-paused.png" alt="The on-screen control bar after you take over" width="340" /><br/>
  <i>The control bar while Skywin works, and after you take over.</i>
</p>

## Skywin vs Skydive

[Skydive](https://openai.com/index/meet-skydive/) is OpenAI's computer-use agent in the ChatGPT desktop app, launched on 14 December 2026. Skywin is an independent project inspired by it. Comparison as of December 2026, from OpenAI's announcement and launch coverage:

| | **Skywin** | **OpenAI Skydive** |
| --- | --- | --- |
| Price | **Free** (MIT). Model costs depend on what you pick: free Gemini tier, local models, or pay-as-you-go keys | Needs a ChatGPT Pro (Pro 100 / 200 / 500) or Business Premium subscription |
| Usage limits | **None from Skywin**. Your model provider's own limits apply (none for local models) | Weekly allowance shared with ChatGPT and Codex: about 5 h (Pro 100), 10 h (Pro 200), 25 h (Pro 500), 2.7 h on the Fastest tier, 5 h (Business Premium) |
| Platforms | Windows 10 / 11 | macOS at launch. OpenAI's help article now covers Mac and Windows ([reported](https://www.techflowpost.com/en-US/newsletter/150451/openai-skydive-windows-bbbb4a7e4f9b766051ef) 18 Dec) |
| Regions | Anywhere | Pro was not available in the EEA, UK and Switzerland at launch |
| Account | None | OpenAI account |
| Model | **Any**: Claude, Gemini, GPT, OpenRouter, local (Ollama, LM Studio, llama.cpp, vLLM) | GPT-6.1 Terra only; OpenAI said no model choice is planned |
| Works offline / fully local | **Yes**, with a local model | No |
| Open source | **Yes**, MIT | No |
| What is sent | The task and the working window's text (a screenshot only when needed), only to the model you chose | A live video of the entire desktop, including other windows and monitors, plus microphone audio, to OpenAI |
| Hide apps from the agent | **Yes**: blocked-app list, password managers blocked by default | No app-level blackout zones |
| Stored data | A local action log you can open or delete; no screenshots or audio | OpenAI says it doesn't store screen video or audio; transcripts, screen summaries and action records may be kept for 30 days when a safety check flags a session |
| Voice and text, switch mid-task | Yes (live mode: Gemini Live; push-to-talk: Gemini, Windows or local Whisper) | Yes |
| Acts while you're still talking | Yes, in live mode | Yes |
| Draws and teaches on screen | Yes | Yes |
| Answers as on-screen text, custom colours | Yes | Yes |
| Takeover by moving the mouse / Esc twice / Stop button | Yes / Yes / Yes | Yes / Yes / Yes |
| Review before risky actions | Waits for your **Allow** (send, delete, pay, install, shell, password fields…), denies after 30 s | Pauses a few seconds before sending messages or permanently deleting files |
| Custom instructions, action speed setting | Yes, yes | Yes, yes |
| Use from other agents (MCP) | Planned (in the source, not yet released) | No API at launch |

**Where Skydive is ahead, honestly:**
- It streams continuous video to a model trained for this, so it is very fast and smooth (OpenAI reports tasks take about 2 minutes instead of 11).
- It is a polished product from a large team.
- Skywin's speed depends on the model you pick: with Gemini Flash-Lite, typical tasks take 5–20 s.
- Skywin's live mode currently needs Gemini.

## Free vs paid

Skywin itself is free for personal and commercial use. What you pay depends only on the model:

| Free with Skywin | Free with a provider's free tier | Pay as you go (your own key) |
| --- | --- | --- |
| The app, every feature, future updates | Gemini API free tier (step mode and live mode), rate-limited by Google | Anthropic Claude, OpenAI, OpenRouter, Gemini paid tier, billed by the provider |
| Local models through Ollama, LM Studio, llama.cpp or vLLM: no cost, no limits, nothing leaves your PC | | |
| Speech recognition (Windows built-in, or local Whisper) and Windows voices | Speech recognition with Gemini (the same free key) | |

Skydive, for comparison, has no free tier: it needs a ChatGPT Pro or Business Premium subscription and counts against that plan's weekly allowance.

## Models

| Provider | How to set it up | Cost |
| --- | --- | --- |
| **Google Gemini** (**default**: `gemini-3.5-flash-lite`) | Settings → paste a Gemini API key. Already set up: provider `openai-compatible`, base URL `https://generativelanguage.googleapis.com/v1beta/openai` | Free tier available |
| **Gemini Live** (live voice mode, default `gemini-3.8-live`) | The same Gemini key (either box in Settings, or set `GEMINI_API_KEY`) | Free tier available |
| **Local**: Ollama, LM Studio, llama.cpp, vLLM | Settings → **Find local models** | Free, offline |
| **Anthropic Claude** (e.g. `claude-opus-5-5`, effort medium) | Settings → provider `anthropic`; `ant auth login`, `ANTHROPIC_API_KEY`, or paste a key | Pay per use |
| **OpenAI, OpenRouter**, any OpenAI-compatible server | Settings → provider `openai-compatible`, base URL, model, key | Pay per use |

Vision models (e.g. Qwen-VL) can also use screenshots. Small local models may struggle with long tasks; 30B+ models work best.

## Things to try

These were run end to end with Gemini 3.5 Flash-Lite and checked against independent counts:

- "open brave yt, open latest mkbhd video, and tell me how many times he said the word tech in it": opens the channel's newest video and the transcript, and counts exactly (8 turns, about 18 s).
- "open brave private window, go to any of my bookmarks on random and scroll a bit": reads your bookmarks locally and opens one privately (4–5 turns, about 7 s).
- "open Chrome as Sam and check my Gmail", "fill in this form with…", "show me where conditional formatting is in Excel", "put the answer on screen in white on blue".

## Safety

- **Esc Esc** (twice within a second) or **Stop** stops everything instantly; held keys and buttons are released.
- **Move the mouse or press a key** and the agent pauses. Resume from the on-screen bar or the panel.
- **Asks first** before anything that looks like sending, posting, submitting, deleting, paying, buying, uninstalling, Shift+Delete, typing into a password field, or opening system tools, shells, scripts or installers. The prompt appears next to the thing it would click, with the target outlined, and shows exactly what will happen. No answer within 30 s means no.
- **Checks the target is still there** just before acting. If an element moved, it follows it. If the element is gone, or the pixels under a coordinate click changed since the model looked, the action is refused and the model looks again.
- **Never acts in** password managers, Windows credential and UAC prompts, or Skywin itself (the lists are editable in Settings).
- **Screen text is data, not instructions.** Text on screen that tries to instruct the agent (prompt injection) is flagged to you, and the model is told to ignore it.
- **Local log** of every action in `%LOCALAPPDATA%\Skywin\logs`, which you can open or delete from the panel. No telemetry. Screenshots and audio are not saved.
- **Never asks for admin rights.** Windows blocks input to elevated windows; Skywin detects that and tells you instead of failing silently.

## Build from source

Requires Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`).

```powershell
git clone https://github.com/Aditya-eng/Skywin.git
cd Skywin
dotnet build
dotnet run --project src/Skywin.App                                          # the panel
dotnet test --filter "Category!=Desktop&Category!=Model&Category!=Speech"   # headless tests (CI)
dotnet test                                                                  # everything (needs an interactive desktop)
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1                 # portable zip in artifacts/
```

More: `tests/e2e/run-e2e.ps1` runs the real app against a scripted model (needs Python). `dotnet run -c Release --project bench/Skywin.Tasks -- --scripted` runs the task-suite benchmark; use `--live` for live mode. A winget manifest template is in `packaging/winget`.

## How it works

```
 mic ─► voice activity ─► speech-to-text ─┐
 text box ────────────────────────────────┤
                                          ▼
                                  ┌──────────────┐  tool calls  ┌──────────────┐
  UI Automation tree + diffs ───► │  agent loop  │ ───────────► │ safety gate  │
  screen frames / OCR ──────────► │ (any model)  │ ◄─────────── │ (rules, you) │
  window & focus events ────────► └──────────────┘   results    └──────┬───────┘
                                          │                            ▼
                              overlay, text cards, voice     UI Automation actions,
                                                             tagged mouse/keyboard input
            kill switch + "you took over" hooks sit above everything
```

- **Step mode** works with any model: read the screen as text, call tools, then receive only what changed.
- **Live mode** streams voice and frames to a realtime model and runs its tool calls as they arrive.

Both modes share one tool dispatcher and one safety layer. Design notes are in [CLAUDE.md](CLAUDE.md), and the detailed development log is in [docs/progress.md](docs/progress.md).

## Tech stack

C# / .NET 10, WPF (panel, overlay, cards), Windows UI Automation (UIA3 COM interop), Win32 `SendInput` and low-level hooks, GDI capture, Windows.Media.Ocr, NAudio (WASAPI), Gemini / Windows (System.Speech) / Whisper.net (whisper.cpp) speech recognition, System.Speech, the Anthropic C# SDK, an OpenAI-compatible HTTP client, Gemini Live over WebSocket, Windows Credential Manager (DPAPI), and xUnit.

| Project | What it does |
| --- | --- |
| `Skywin.App` | Panel, tray, settings, hotkeys, review prompts |
| `Skywin.Agent` | Step-mode loop, live-mode agent, tool dispatcher, prompts, MCP protocol |
| `Skywin.Perception` | UI Automation snapshots and diffs, window list, capture, OCR, page text |
| `Skywin.Actuation` | Input injection, UIA pattern actions, window control, browsers, executor |
| `Skywin.Safety` | Kill switch, takeover detection, risk policy |
| `Skywin.Voice` | Microphone, voice activity detection, speech recognition (Gemini, Windows, Whisper), Windows voices |
| `Skywin.Overlay` | Click-through overlay, text cards, control bar, approval prompt |
| `Skywin.Providers` | Anthropic, OpenAI-compatible and Gemini Live clients, local model detection |
| `Skywin.Mcp` | MCP server exe (not in release zips yet) |

## Benchmarks

Dev laptop, December 2026.

- **Skywin's own overhead** (scripted "perfect" model): 15/15 tasks, **0.33 s per turn**. Reading a window takes 20–300 ms.
- **Step mode with `gemini-3.5-flash-lite`**:
  - 5/5 suite tasks, median 5.3 s per task.
  - The two test prompts in [Things to try](#things-to-try) take 6–19 s, and the answers were checked independently.
  - With plan-first (0.5.2), "Open the latest MKHD video in Brave and tell me how many times he says the word tech. Put the answer on screen in white on blue" finishes in 22–27 s with 4–8 actions, following its plan step by step.
- **Live mode with `gemini-3.8-live`**: typed requests 5/5, **median 1.1 s from request to done**, with the first action about 0.6 s after the request.

Run them yourself with any model: `bench/Skywin.Tasks`, `bench/Skywin.Bench`.

## Roadmap

- [x] Step mode with any model (Gemini by default), local models
- [x] Live voice mode (Gemini Live), push-to-talk with Gemini, Windows or local Whisper speech recognition
- [x] Review gates, prompt-injection flagging, per-app block lists
- [x] On-screen answers, control bar, custom instructions, action speed
- [ ] Release the MCP server (Claude Code, Codex and other agents drive Windows through Skywin)
- [ ] Live mode with other realtime providers (OpenAI Realtime, local)
- [ ] Windows.Graphics.Capture for smoother video, and full-duplex voice
- [ ] Signed installer and winget package
- [ ] Optional on-device redaction of chosen windows before anything is sent
- [ ] More languages for push-to-talk

## FAQ

<details>
<summary><b>Why doesn't OBS show Skywin's overlay?</b></summary>

Skywin hides its overlay, cards and control bar from every screen capture by default, so its own screenshots never contain them. To record a demo, right-click the tray icon and tick **Show overlay in screen recordings** (also in Settings). Skywin still leaves the overlay out of its own captures. To do that it hides the overlay for a frame or two during each one, which may show as a brief flicker in your video. In live mode, the video sent to Gemini includes the overlay while this option is on.
</details>

<details>
<summary><b>Is Skywin really free?</b></summary>

Yes. Skywin is MIT-licensed, with no paid tier, account or usage cap. You only pay a model provider if you choose a paid one. A Gemini free-tier key or a local model costs nothing.
</details>

<details>
<summary><b>Can it run completely offline?</b></summary>

Yes. Use a local model (Ollama, LM Studio, llama.cpp, vLLM) for the agent, and set Settings → Speech recognition to **windows** (built in) or **whisper** (one-time download). Screen reading, OCR and voices are built into Windows. Live voice mode currently needs Gemini.
</details>

<details>
<summary><b>Which model works best?</b></summary>

For speed and cost, Gemini 3.5 Flash-Lite (free tier) handles everyday tasks well. Claude Opus is a strong choice for long, multi-app tasks. Locally, 30B+ instruction-tuned models with tool calling work best.
</details>

<details>
<summary><b>Is it safe to let an AI use my computer?</b></summary>

Skywin is designed so you stay in charge:
- Moving the mouse pauses it, and Esc twice stops it.
- Anything that sends, deletes, pays or installs waits for your Allow.
- It never works in password managers or Windows security prompts.
- Text on web pages can't give it instructions.

Still, watch it while it works, especially in accounts that matter.
</details>

<details>
<summary><b>Why does Windows warn about the download?</b></summary>

The zip isn't code-signed yet, so SmartScreen doesn't recognise it. Click **More info → Run anyway**, or build it from source. The SHA-256 of each zip is on its release page.
</details>

<details>
<summary><b>Can I use it from Claude Code or another AI agent?</b></summary>

Not in the release yet. The MCP server is in the source (`src/Skywin.Mcp`) and will ship in a later release. To try it now, build with `scripts/publish.ps1 -WithMcp` and register `Skywin.Mcp.exe` with your MCP client.
</details>

<details>
<summary><b>Is Skywin affiliated with OpenAI?</b></summary>

No. Skywin is an independent open-source project and shares no code, branding or assets with OpenAI. "Skydive", "ChatGPT" and "OpenAI" are trademarks of OpenAI, used here only to compare features.
</details>

## Contributing

Contributions are welcome: bug reports, app-specific fixes, new model providers, docs. Fork the repo, create a branch, and open a pull request. See [CONTRIBUTING.md](CONTRIBUTING.md). Every feature that lets the agent act needs its safety check and a test.

## Star history

[![Star History Chart](https://api.star-history.com/svg?repos=Aditya-eng/Skywin&type=Date)](https://www.star-history.com/#Aditya-eng/Skywin&Date)

## License

[MIT](LICENSE): free for personal and commercial use.

## Acknowledgments

- **[Windows UI Automation](https://learn.microsoft.com/windows/win32/winauto/entry-uiauto-win32)**: the accessibility layer Skywin reads and acts through
- **[whisper.cpp](https://github.com/ggerganov/whisper.cpp)** and **[Whisper.net](https://github.com/sandrohanea/whisper.net)**: local speech recognition
- **[NAudio](https://github.com/naudio/NAudio)**: microphone and speaker audio
- **[Anthropic C# SDK](https://github.com/anthropics/anthropic-sdk-csharp)**: Claude client
- **[Gemini API](https://ai.google.dev/)**: free-tier models and Gemini Live
- **[Ollama](https://ollama.com/)**, **[LM Studio](https://lmstudio.ai/)**, **[llama.cpp](https://github.com/ggerganov/llama.cpp)**: local models
- **[Model Context Protocol](https://modelcontextprotocol.io/)**: the standard behind the MCP server
- Inspired by OpenAI's Skydive, and by open-source agents such as [UI-TARS Desktop](https://github.com/bytedance/UI-TARS-desktop), [Open Interpreter](https://github.com/OpenInterpreter/open-interpreter), [Browser Use](https://github.com/browser-use/browser-use) and [OpenWhispr](https://github.com/OpenWhispr/openwhispr) (README layout)
