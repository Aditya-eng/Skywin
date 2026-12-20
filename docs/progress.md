# Progress log

Handoff notes so work can stop and resume cleanly. Newest first.

## 2026-12-21 · v0.5.4: overlay in screen recordings (option)

The user recorded a demo in OBS and the overlay was missing. That is by design: every Skywin window had `WDA_EXCLUDEFROMCAPTURE`, so the agent's own BitBlt screenshots and OCR never contain it.
- `Skywin.Overlay/OverlayCapture`: one switch, `Recordable` (setting `RecordOverlay`, default off; tray item "Show overlay in screen recordings"). It covers the overlay windows, cards and control bar (`FloatingWindow`), and confirm prompts. Windows register with `Track` and get `WDA_NONE` while recordable.
- `HideForOwnCapture()` switches them back to excluded, calls `DwmFlush`, and restores them when disposed. It is reference-counted and runs on each window's dispatcher with a 500 ms limit.
- `ScreenCapture.HideOwnWindows` is the hook the app sets. `Capture(rect)` hides Skywin's windows by default. Live-mode frames pass `includeOwnWindows: true`, because hiding at 1 fps would flicker in the recording, so Gemini Live sees the overlay while the option is on. `Frame.IncludesOwnWindows` makes `CheckPixelsFresh` capture the same way as its reference frame.
- Verified on desktop 2 with `OverlayDesktopTests.Recordings_can_show_the_overlay_while_Skywins_own_captures_leave_it_out`. With the option off, a recorder-style capture sees 0 overlay pixels. With it on, it sees the overlay; Skywin's own capture taken in between sees 0, and the overlay is back right after. 266 headless tests pass.

## 2026-12-20 · v0.5.3: quiet by default, plan in the background

The user asked that Skywin not speak, only show text, and that the plan card be hidden ("just execute, plan goes on in the background").
- `SpeakReplies` now defaults to off. In step mode, replies are spoken only when it is on. In live mode, `LiveAudio.Muted` drops Gemini's reply audio, and `MainWindow.ShowModelText` gathers each live reply (up to the turn-complete newline) and shows it as a card.
- New `ShowPlan` setting, off by default. The planner, the `plan` tool, `[Plan]` reminders and the re-plan nudge are unchanged. Only the corner card and the step on the control bar are hidden; the panel feed still lists the plan.
- Tool description change: `say` is described as shown on screen, and spoken only if the user turned on spoken replies.
- 266 headless tests pass.

## 2026-12-20 · v0.5.2: plan before acting

The user ran "Open the latest MKHD video in Brave and tell me how many times he says the word tech. Put the answer on screen in white on blue" in the downloaded 0.5.1. It "randomly clicks whatever it sees": the local action log showed Brave's media-control button, Play, `j`, "More actions", Settings, and three `launch` calls with made-up `watch?v=` IDs. That run took 32 turns and 144 s, and it reported 7 from a different video. The right answer is 20: "I'm Sorry for Starting This" is the newest upload in MKBHD's public feed.

Causes, from the log and a replay on desktop 2:
1. No plan. Flash-Lite lost the YouTube route buried in the long system prompt.
2. `click_text "...more"` matched Brave's toolbar button "Control your music, videos, and more" (85, whole word) while the page was still loading.
3. After a scroll, "Show transcript" had moved, and `Target()` fell back to the smallest clickable under its old spot (a "Views" list item).
4. The model guessed video links.

Changes:
- **Planner**: `TaskPlanner.MakeAsync` is one tool-free call (`Prompts.Planner`: rules plus known routes for YouTube, bookmarks, Gmail and apps). It runs while the first screen is read. The steps (2–8, parsed from numbered or bulleted lines) go into the first message as `<plan>` and into a `[Plan] You are on step N` line after every turn. If planning fails, the task goes on without a plan. Setting `PlanFirst` (default on).
- **Tool schema change**: new `plan` tool (`step`, optional `steps` array). It marks the step being started, or replaces the plan. Calling it again for the same step doesn't reset the count. After `AgentRunner.StuckAfter` (6) acting calls on one step, the model is told to re-plan or `ask_user`. The tool is not offered in live mode or MCP; `ToolDispatcher` answers it with "noted".
- **LinkCheck**: `launch`/`open` addresses whose path, query or fragment holds an ID-like part (letters and digits mixed, 6+) are refused unless that part appeared in the request, a screen or a tool result. Search words (`q`, `search_query`, …) are exempt.
- **ScreenSearch**: `TextMatcher.IsFragment` covers a 1–2 word query inside a label with 3+ more words, not at its start. Such matches score at most `FragmentScore` (65). `click_text` waits and looks again, then refuses rather than clicking only fragments. `Target()` re-finds a moved clickable by role and name and never substitutes an unrelated element; `click_text` re-searches once when the target moved.
- Prompts: never count with the find bar; bookmarks get a single launch. The app shows plan cards, a "Step n/m" pill and rate-limit waits; the bench `--goal` mode prints them (`--no-plan` to compare).

Verified on desktop 2 with `gemini-3.5-flash-lite` and the user's exact prompt, from a clean desktop:
- Before the matcher fixes: the plan was followed, but "...more" hit the media button. 189 s; the count was right (20).
- After: runs 2, 6, 7 and 8 gave **20** in white on blue, in 40, 27, 22 and 24 s with 4–6 actions.
- Run 5 used ctrl+F and got 21. The prompts were fixed, and runs 7 and 8 came after that fix.
- The bookmark goal passed twice (list_bookmarks, one private launch, scroll).
- 266 headless tests and 9 agent desktop tests pass.

Next: watch for the model calling `plan` with the same step every turn (harmless, but it uses tokens). Consider having the planner see a compact form of the first screen for screen-dependent tasks.

## 2026-12-20 · v0.5.1: Talk without a download

The user reported that Talk "requires Hugging Face": push-to-talk used only Whisper, which first downloads a ggml model (75–466 MB) from Hugging Face. That is slow or impossible on a poor connection.

- `Skywin.Voice/SpeechEngines.cs`:
  - `ISpeechTranscriber`, implemented by `WhisperTranscriber`, `GeminiTranscriber` and `WindowsTranscriber`.
  - `SpeechEngines.Choose`: "auto" picks Gemini when there is a Gemini key, else Whisper if already downloaded, else Windows' recognizer, else Whisper (which asks before downloading).
- **Gemini**: one `generateContent` call per utterance, with WAV inline. `thinkingLevel: minimal` cut a sentence from 3–19 s to about 1.3–2.3 s; models that reject it (400) retry once without it, and it stays off for them. 429/500/503 get one retry after 2 s. There are no partial transcripts (one call per utterance). Audio goes to Google, as in live mode.
- **Windows**: System.Speech dictation over the recording (`RecognizeAsync` Multiple until the stream ends). Offline, but rougher: a Windows voice saying "Open Notepad and write hello world" came back as "Open notepad Enright hello world".
- Settings → Speech recognition (auto/gemini/windows/whisper); `SkywinSettings.SpeechEngine` defaults to auto.

Verified with real engines on speech from a Windows voice:
- Gemini heard it exactly.
- The full Talk pipeline (VAD + Gemini) heard a 6 s sentence correctly with 1.8–2.8 s of Gemini time; one run took 8 s on the free tier.
- 226 headless tests pass.

## 2026-12-20 · v0.5.0: Skydive core-feature parity

Research (2026-12-20): openai.com/index/meet-skydive, MacStories, VentureBeat, DataCamp, developersdigest. Skydive's core features, with Skywin's status:

| Skydive core feature | Skywin before | Plan |
|---|---|---|
| Live desktop video + audio tokens, acts while you talk | live mode (Gemini Live, frames on change, mic) | have |
| Speak or type, switch mid-session; mute mic to type | Tell box works in live mode; no mute | **mic mute toggle in live mode (button + Ctrl+Alt+Space)** |
| Panel opened by a shortcut | Ctrl+Alt+Space = talk only | **Ctrl+Alt+Enter: show panel, focus the goal box** |
| Draws circles/arrows/notes to teach | annotate + teaching mode | have |
| Answers in on-screen text; text/background colours on request; X closes it | replies only in the panel (which minimises) or spoken | **`show_text` tool + reply card on screen, colours, × button, cleared on request** |
| Interrupt with new instructions mid-task | Tell box / voice redirect | have |
| On-screen stop control; Esc twice within 1 s | panel Stop (often minimised); Esc×2 within 500 ms | **control pill on screen (Resume/Stop, clickable once you take over); Esc×2 within 1 s** |
| User input beats agent input | takeover pause | have |
| Action speed Deliberate / Balanced / Fast | mouse speed instant/fast/natural | **action speed setting: mouse motion + pause after each action** |
| Custom instructions (standing preferences) | none (only per-app notes) | **Custom instructions setting, sent with every task (step + live)** |
| Pauses before sending messages / permanent deletes | review gates (stricter: needs Allow) | have |
| Usage notices, reminders on long sessions | none | **live mode reminder every 15 min on screen** |
| No screen/audio stored | local log only | have |

All the bold items are done (tool schema change: new `show_text` tool; `clear_annotations` also removes on-screen text):
- **On-screen text** (`Skywin.Overlay/ScreenCards.cs`): `TextCard` is a no-activate, topmost window excluded from capture. It holds selectable text and a × button, and sits at top, center, bottom, corner, or next to an element (`ConfirmPrompt.Place`). One card at a time.
  - `CardColors` parses names and #hex and picks readable text for a background.
  - The panel shows `Say` replies and done summaries as a card (Settings → Show replies on screen). It remembers requested colours until restart.
  - If the agent is about to click where a card is, the card closes instead of the click failing (`HideCardForAgent`).
  - The MCP server shows cards too.
- **Control bar** (`ControlPill`): top center under the banner, with Pause/Resume and Stop. It has WS_EX_TRANSPARENT while Skywin acts, so agent clicks pass through and the agent can never press it. A physical mouse move pauses the session, which makes the bar clickable.
- **Ctrl+Alt+Enter** (`PanelHotkey`): shows the panel and focuses the task box, or the Tell box during a task.
- **Custom instructions**: `SkywinSettings.CustomInstructions`, sent as a `<preferences>` section after the safety rules (`Prompts.Preferences`, at most 2000 characters, the closing tag escaped) in step and live mode.
- **Action speed**: `SkywinSettings.ActionSpeed` (deliberate/balanced/fast; the older `MouseSpeed` maps onto it) → `ActionSpeed` (cursor travel, preview flash, pause after each action via `ExecutorOptions.AfterActionDelay`). Used by the panel and the MCP server.
- **Live mode**: `LiveAgent.MicMuted`; the mic button and Ctrl+Alt+Space toggle it during a live session. The bar shows "Live · N min". Every 15 minutes a corner card reminds that live mode is still listening.
- **Kill switch**: Esc twice within 1 s (was 500 ms).
- **Prompts**: show_text for anything the user should read; "show me where / how do I" points with annotate instead of acting, even outside teaching mode.

Verified: 208 non-interactive tests (35 new). The card and bar were rendered off screen and checked by eye (`ScreenCardRenderTests` writes PNGs to `%TEMP%\skywin-preview`).
Not yet verified on a real desktop: the bar's click-through switching and the × button with real mouse input. Run on desktop 2 when the user is away: start a task, move the mouse, press Resume and Stop on the bar; ask "show me the answer on screen in white on blue".

Release decisions (user, 2026-12-20): Gemini is the default model for new installs (`SkywinSettings` defaults to openai-compatible + Google's endpoint + gemini-3.5-flash-lite, and `ProviderFactory` lets one Gemini key serve both modes). The MCP server is left out of release zips for now (`publish.ps1 -WithMcp` adds it) and is unregistered from the dev machine's Claude Code; it will ship later. The README was rewritten in the style of OpenWhispr's, with CHANGELOG.md and CONTRIBUTING.md added.

Not matched on purpose: model speed tiers and usage quotas (bring-your-own model); OpenAI's server-side safety probes (Skywin uses local rule-based gates instead).

## 2026-12-20 · v0.4.0: both test goals pass end to end (Gemini Flash-Lite, Brave, virtual desktop 2)

Results, each run from an empty desktop 2 (`run-goal.ps1` refuses to start unless desktop 2 is showing, and switches back to desktop 1 afterwards):

| Goal | Run | Turns | Time | Tokens | Answer / result | Verified |
|---|---|---|---|---|---|---|
| newest MKBHD video, count "tech" | 7 | 8 | 18 s | 54k | 20, in "I'm Sorry for Starting This" (newest, 1 day old) | independent regex over the raw transcript lines: 20 |
| same | 8 | 8 | 19 s | 76k | 20 (the model also typed "tech" in the transcript's search box; not counted) | same |
| private window, random bookmark, scroll | 1 | 5 | 7 s | 42k | a Wikipedia article from the bookmarks | window "… (Private)" with "You're Private"; URL is in the Bookmarks file; the article heading is scrolled above the window |
| same | 2 | 4 | 6 s | 25k | a different bookmark (a YouTube video) | URL is in the Bookmarks file |

What the failed runs taught, and the fixes:
- **No titles on the channel's Videos page.** The thumbnails were on screen but every title and date sat just below the window, and the view drops off-screen elements, so the model clicked screenshot coordinates. One run counted in the wrong video ("Smartphone Awards 2026!", 3 days old): it answered "1", correctly counted but in the wrong video. Another drifted into other channels and made up an answer.
  - Fix: `ScreenObserver` adds a glimpse of what is just below to every full view (`PageText.BelowFold`). It covers the next 1.5 screens, in page order, each text once, skipping bare numbers and the left/right 15% (side menus). It reads with off-screen elements included, on full reads only.
- **click_text only saw what was visible**, so "...more" hit the visible "More actions".
  - Fix: if nothing visible matches exactly, it takes the first off-screen clickable in the front window that matches better (score ≥ 85), uses UIA ScrollIntoView (or Focus) to bring it into view, logs it as `scroll_into_view`, then clicks it. If nothing is found at all it looks again after 1.5 s, for pages still loading.
- **Input boxes counted as page text**: "tech" typed into the transcript search box gave 21 instead of 20. Fix: `edit`/`combobox` are not page content.
- **The model finished without answering.** Fix: the prompt says a question isn't done until the answer is in done's summary, or done reports failure. It also spells out the YouTube transcript route.
- **A key press paused one run** (someone at the PC). The pause reason now names the key and whether software sent it. Paused goal runs stop after 20 s.
- **Two windows were opened on the user's desktop 1.** In both cases the screen had switched back to desktop 1 and launch ran anyway. Both windows were closed. All live runs now go through the guard scripts (`run-goal.ps1`, `on-desktop2.ps1`, `clean-d2.ps1`, kept outside the repo), which close only Brave windows on the hidden desktop.

Rate limits: one run waited 44 s on Gemini's per-minute limit and then carried on (`RateLimit`).

v0.4.0 published to `artifacts/Skywin-0.4.0-win-x64`; the panel starts. The local Claude Code MCP registration points at it, and the MCP server lists count_text, read_text and list_bookmarks. 173 non-interactive tests pass.

Next: run the Desktop/Speech test categories and the e2e script on a quiet desktop; try more everyday goals (Gmail draft, file explorer, settings) the same way.

### Earlier the same day: reading pages, counting, private windows, bookmarks, smaller conversations

Test goals from the user, run with gemini-3.5-flash-lite through `Skywin.Tasks --goal <file>`:
1. "open brave yt, open latest mkbhd video, and tell me how many times he said the word "tech" in it"
2. "open brave private windows go to any of my bookmarks on random and scroll a bit on that page"

What the first run of goal 1 showed:
- The model sent `launch {profile:""}`, which was an error.
- It typed into the address bar, then clicked "Search" and "Cancel".
- It clicked a video without checking it was the newest.
- It had no way to count words.
- After 16 turns in 23 s it hit Gemini's free-tier limit of 250k input tokens per minute (HTTP 429), because every turn resent every earlier screen.

Built (tool schema change: new `count_text`, `read_text`, `list_bookmarks`; `launch` gains `url` and `private`):
- `ScreenHistory.Elide` (ChatCompletions provider): keeps the newest full screen and anything after it (at least the last two); older screens shrink to their header line. Only the newest screenshot is kept.
- `RateLimit`: on 429/503, waits as long as the server asks (`retryDelay` or `Retry-After`), at most 65 s per wait and 3 min per request. A per-day quota fails at once with a clear message.
- `PageText` (Perception/Search):
  - Reads a window's whole text, off-screen parts included, each piece once (a child repeating its parent's label is skipped).
  - `within` narrows it to a section by its title. The section is the largest container the title still heads (never one almost as wide as the window). When the browser flattened the page, as Brave does with YouTube (transcript, comments and recommendations are siblings), the section is the title's header row plus the following blocks that keep the same column position and width.
  - `Count` counts whole words, case-insensitive ("tech-obsessed" counts as "tech"). Longer words ("technology") are listed separately, not counted.
  - Checked on a real YouTube transcript in a window on another virtual desktop, read without input: 20 for "tech", equal to an independent regex count of the raw transcript lines. The page as a whole contains 25 (comments, AI summary).
- `launch`:
  - `url` opens the page in a new window of the browser (`--new-window`; otherwise a running browser hands the URL to its last window, which may be on another virtual desktop). It then waits for a real page title.
  - `private` maps to `--incognito` / `--inprivate` / `-private-window`. Saying "private" or "incognito" in the goal sets `PreferPrivate`, so later `open` calls stay private.
  - An empty profile is ignored. Bare domains ("youtube.com") count as web addresses.
- `list_bookmarks`: reads the Chromium Bookmarks file of the profile in use (last launched, else Local State `last_used`). More than 30 come back as a random sample of 30. The call is logged. Called only when the user asks about bookmarks; the names go to the configured model.
- `click_text`: a matched element that is itself clickable is pressed directly (the first run "clicked Search" on the overlapping clear button "Cancel"). Under a label, a clickable carrying the same words wins over the smallest one. `find_text` reports the same target.
- Prompts (step and live): launch with url instead of typing; youtube.com/@channel/videos lists a channel's newest videos first; count_text/read_text for transcripts and long text (never count by reading); list_bookmarks; private.
- Bench:
  - `Skywin.Bench --dump <out> [title|hwnd:N]` writes the whole tree, off-screen parts included.
  - `--invoke <hwnd> <name|aid=..>...` presses buttons by UIA pattern only.
  - `--count <hwnd> <word> [within]`.
  - `Skywin.Tasks --goal <file> [--answer ..] [--minutes n]` runs a goal on the real desktop and prints every step.
- 171 non-interactive tests pass.

Desktop note: the user works on virtual desktop 1 and asked for testing on desktop 2. Windows shows one desktop at a time and injected input goes to the shown one, so live runs need the user away from the PC. Reading a hidden desktop's windows (UIA) works and sends no input.

Next:
1. With the user's OK, switch to desktop 2 and run both goals with Gemini until they finish correctly, then switch back.
2. Close the test Brave windows left from the first run: one on desktop 1 ("New Tab"), one on desktop 2 (a YouTube video).
3. Publish v0.4.0 and update the MCP registration.

## 2026-12-19 · v0.3.0: "eyes" (click_text / find_text), browser and profile routing, COM crash fixed

User report: an "Unexpected HRESULT" crash; asked for Chrome but got Edge; asking for a profile by name should find it on screen and click it, the way eyes would. (They were still running the 0.2.0 build.)

Causes:
- **"Unexpected HRESULT ... COM component"**: `UiaChangeWatcher`'s constructor registering the focus-changed handler. Windows sometimes refuses this when several UIA clients start at once; it was reproduced as a flaky test. It is now retried 3 times, after which Skywin carries on without focus events (`FocusEvents` is false and waits use their time limits).
- **Edge**: the model (Gemini Flash-Lite) chose `launch msedge` itself. It saw only the front window and knew nothing about the installed browsers.
- **Profile clicking**: the model had to find ids in one window's tree, but Chrome's profile picker draws account names only as pixels.

Built (tool schema change: new `click_text` and `find_text`; `launch` gains `profile`):
- `src/Skywin.Perception/Search/`:
  - `TextMatcher` scores matches: exact 100, whole words 85–90, substring 70, any order 60, close spelling ~48–58.
  - `ScreenOcr` runs Windows.Media.Ocr over the virtual screen, tiled to MaxImageDimension.
  - `ScreenSearch` looks at the window being worked in first, pixels included, before anything else counts. That window is `ScreenObserver.TargetSelector()`, which skips the panel and an MCP client's terminal.
  - It counts only what is visible (WindowFromPoint must return the element's window).
  - Ranking: clickable roles +8; edit/combobox and value matches −25 (clicking them edits); large containers −15; paragraphs −10; front window +12; a clickable element containing a matching label +6. This puts a profile card above its "More actions" button and its rename box.
  - It never searches Skywin processes, blocked apps or skipped windows.
  - Windows projects now target `net10.0-windows10.0.19041.0`.
- `ToolDispatcher.ClickTextAsync`:
  - Finds the matches, prefers the front window, and brings the match's window forward. `ActionExecutor.BringToFrontAsync` checkpoints, refuses blocked apps and logs.
  - Clicks the smallest clickable element under the label (`ClickableAt`) by id, or else the point.
  - If equally good matches (within 2 points) lead to different elements, it clicks nothing and lists them, so the model asks the user or uses `near`.
  - `find_text` lists the matches with the id a click would hit.
- `Browsers` (Actuation):
  - Knows the installed browsers (App Paths) and the default (UserChoice).
  - `Mentioned` picks out the browser named in the goal, a later redirect or a live transcript. The last mention wins, and a bare "edge" counts only in phrases like "open edge".
  - Reads profiles from Local State `info_cache`. `MatchProfile` matches the profile name, the account name, the email or the email's local part. Emails are matched locally and never sent to the model; several matches are reported, not guessed.
  - Executor: `PreferredBrowser` overrides the model's browser choice. Web addresses open in that browser, or in the browser started this session, with the same profile. `launch {app, profile}` becomes `--profile-directory`.
- `DesktopContext`: the first message (step mode) and the live start context list the open windows and the installed, default and requested browsers.
- Prompts (step, live, MCP instructions):
  - use click_text for things that have a name
  - use exactly the app the user names
  - use launch with a profile
  - ask when a match is ambiguous
- The panel shows the version and warns when a newer `Skywin-x.y.z-win-x64` build sits next to it.
- `WindowControl.FocusAsync`: a refused Alt tap no longer aborts launch.
- Bench:
  - `Skywin.Bench -- --find "<text>" [n]` prints search results with scores.
  - `Skywin.Tasks -- --see <file.jsonl>` runs tool calls through the real dispatcher on the desktop, without a model.

Verified on the dev PC:
- `--find` on Chrome's profile picker:
  - A profile's name ranks its card first, above "More actions" and the rename box, in 65 ms when the front window has an exact match.
  - An account name shared by three profiles gives three equal matches.
- `--see`:
  - `launch chrome` with a profile given by its email name opened that profile directly in 0.4 s.
  - A shared account name reported the three matching profiles.
- Before the front-first fix, `click_text` clicked a matching item in another visible browser window, because Chrome's pixels weren't read once a match existed elsewhere. Fixed: the pixels are read whenever the front window has no strong match, and front-window matches take precedence.
  - The rerun stopped because the user was using the PC, so the safety layer paused it. **The end-to-end click on the picker after the fix is not yet verified.**
- 154 non-interactive tests pass, run 5 times in a row (`SeeingTests`: matcher, browser mention and identify, profiles, ranking, ClickableAt, launch routing in dry run).
- The local Claude Code MCP registration points at `artifacts/Skywin-0.3.0-win-x64`.
- Claude Code's Bash tool on the dev PC cannot send input (SendInput returns 0); run input tests from PowerShell.

Next:
1. On a quiet desktop, run `Skywin.Tasks --see` with the picker scenario: launch chrome; click_text an ambiguous account name (expect the list); click_text a unique profile name (expect that profile to open).
2. Run a full Gmail task with Gemini.

## 2026-12-19 · v0.2.2: the "Operation timed out" root cause, adaptive screen reads

**Cause (reproduced):** not slow apps and not the model. After the agent chose a profile in Chrome's profile picker, the next screen read targeted the picker window while it was closing. UIA returned UIA_E_ELEMENTNOTAVAILABLE 0x80040201 (Windows shows it with the generic "event subscribers" text), or UIA_E_TIMEOUT 0x80131505 when the dying window hung. The v0.2.1 retry re-read the same dying window. Repro: `bench/Skywin.Bench -- --chrome-picker <chrome.exe>`: before the fix the first read after the click fails at ~0.2 s; with the fix the agent's next read returns the new Chrome window in ~0.5 s after 1 failed attempt (3/3 runs).

**Measured read times** (`bench/Skywin.Bench -- --open label=cmd|args ...`: opens a new window, reads it every 0.3 s for 12 s from the moment it appears, closes it; only timings and counts are printed):

| target | first read | max | elements |
|---|---|---|---|
| Gmail (Chrome cold start) | 119 ms | 119 ms | 44 -> 414 |
| YouTube (Chrome cold start) | 133 ms | 133 ms | 44 -> 185 |
| File Explorer, Home | 249 ms | 463 ms | 103 |
| File Explorer, Downloads | 485 ms | 485 ms | 100 -> 218 |
| Camera | 214 ms | 261 ms | 14 -> 26 (sparse: screenshots needed) |
| Settings | 173 ms | 173 ms | 8 -> 117 |
| Notepad | 497 ms | 497 ms | 60 |

No read came near the old 5 s limit.

**Fix** (`ScreenObserver.ReadTarget`): each failed read waits (200 ms doubling to 2 s) and **re-picks the target window**. Per-read limit = max(8 s, 4x the slowest read seen for that process), doubling after each failure, all within `ReadBudget` (setting `screenReadSeconds`, default 60, Settings box, 5-600). When the budget runs out: the "unreadable" view and a screenshot, as before. `UiaTreeReader.Timeout` is now settable (it also bounds actions on elements). Slow reads (>2 s or with retries) are logged as session `slow_read` and shown in the panel's activity list, and the MCP server logs them too. Test: `ScreenReadTests` (a vanished window gives the unreadable view, retries re-pick the target). 122 non-interactive tests pass. MCP registration now points at `artifacts/Skywin-0.2.2-win-x64`.

Local models (user question): this PC has an i7-14700HX, 32 GB RAM and an RTX 4070 Laptop GPU with 8 GB VRAM. No Ollama or LM Studio is installed. Next step if the user installs one: run `bench/Skywin.Tasks` against it and compare with gemini-3.5-flash-lite (5/5, 5.3 s median).

## 2026-12-18 · v0.2.1: fixes from the user's test; Claude via MCP

Done (121 non-interactive tests pass; `artifacts/Skywin-0.2.1-win-x64` published and both exes smoke-tested):
1. `ScreenObserver.Observe` no longer throws on UI Automation failures (Chrome timeouts 0x80131505 / 0x80040201): it retries once after 300 ms, then returns an `view="unreadable"` observation with a root-only snapshot (the agent then takes a screenshot) and forces a full read next time. The panel's catch-all now says "Error:" / "Couldn't read the screen:" instead of "Model error:".
2. Panel auto-minimise (`settings.autoMinimize`, default on, checkbox in Settings):
   - `Deactivated` + 300 ms timer -> minimise if another app's window is in front and the state isn't Running. Checked on the real desktop: starting Notepad in front of the panel minimises it.
   - `ExecutorOptions.IsBlockedPoint` -> `TuckForAgent`: a target under the panel minimises the panel (only when the overlay exists) instead of failing; the panel comes back, without taking focus, when the session ends.
   - Session start restores the panel; a pause no longer does.
   - Rule 7 is reworded in CLAUDE.md: the overlay is the "in control" indicator; minimising pauses only without an overlay.
   - Ask dialogs no longer take a minimised owner.
3. `WindowControl.SplitCommand`: `launch chrome --profile-directory="Profile 1"` -> program + arguments (tests in `LaunchCommandTests`).
4. MCP server: the window in front at startup, when it is a terminal or editor (WindowsTerminal, cmd, pwsh, Code, Claude...), is skipped as the target (`WindowList.TargetSkipping`).
5. Registered in Claude Code at user scope: `claude mcp add skywin -s user -- <repo>\artifacts\Skywin-0.2.1-win-x64\Skywin.Mcp.exe` (remove with `claude mcp remove skywin -s user`). A new Claude Code session loads it. Republishing to the same folder fails while a session holds the exe.

Not verified yet: the Desktop/Speech test categories and e2e (they inject input, and the user was at the PC); a full MCP session driven from Claude Code; the Anthropic provider against the real API (no Console key on this PC).

Next step: the user tests (a) Claude Code + skywin MCP and (b) the panel with auto-minimise; then run the Desktop tests and e2e on a quiet desktop.

## 2026-12-18 (later) · Paused: findings from the user's real test, next fixes (no code changed yet)

The user tested v0.2.0 (step mode, gemini-3.5-flash-lite) on "open chrome, open gmail, draft and send a mail". Causes from `%LOCALAPPDATA%\Skywin\logs\actions-2026-12-18.jsonl`:
1. "Model error: Operation timed out (0x80131505)" / "(0x80040201)" are **UI Automation COMExceptions** from `ScreenObserver.Observe` -> `UiaTreeReader.ReadOnce` on Chrome's tree, not model errors. They escape to `MainWindow.RunAsync`'s catch and end the session. Fix: in `Observe`, catch COMException, retry once after ~300 ms, else return a stub observation (`view="unreadable"`, root-only snapshot, so NeedsPixels triggers a screenshot) and force a full read next time; relabel the catch-all as "Error" (or "Screen reading failed" for COMException).
2. Clicks fail with "that point is covered by the Skywin panel": the Topmost panel sits over targets. Fix: in `CreateExecutor`, set `ExecutorOptions.IsBlockedPoint` so a point under the panel minimises the panel (when the overlay exists) and waits up to ~800 ms, instead of failing; restore it (without activating) when the session ends if the agent tucked it.
3. The user wants **the panel to minimise when they click another window**. Plan: setting `AutoMinimize` (default true, checkbox in Settings). On `Deactivated`, a 300 ms DispatcherTimer; minimise if the panel is still inactive, the foreground window is not ours, and the state is not Running (agent-driven focus changes don't count; a user click during a run pauses first). Change the `StateChanged` "Rule 7" handler to pause only when there is no overlay (the overlay banner and frame are the indicator now); update CLAUDE.md rule 7 wording to match. In `Dialogs.cs`, don't set a minimised owner (`Owner = owner.IsVisible && owner.WindowState != Minimized ? owner : null`).
4. `launch` of `chrome --profile-directory="Profile 1"` fails: `WindowControl.ShellOpenAsync` passes the whole command line as the file name. Fix: a `SplitCommand` helper (an existing file or URL as is; a quoted first token; the longest existing-file prefix; else split at the first space -> FileName + Arguments), with tests.
5. MCP: `WindowList.Target()` picks the foreground window, which in MCP use is the client's terminal. Plan: in `Skywin.Mcp`, record the foreground window at startup if its process is a terminal or host (WindowsTerminal, cmd, powershell, pwsh, conhost, OpenConsole, Code, Claude, mintty) and have the `TargetSelector` skip it.

**The user asked to use Claude (Opus 5.5, medium) instead of Gemini.** A live model is not required: step mode works with any tool-calling model. Two routes:
- **Claude Code drives Skywin through the MCP server** (uses the Claude Code session itself, no API key; no voice): `claude mcp add skywin -s user -- "<publish dir>\Skywin.Mcp.exe"`, then restart Claude Code; pick Opus and medium effort in /model. Planned: register it for the user after republishing (path must be the final publish folder; a running server locks the exe).
- **The panel with the Anthropic API** (voice and hotkey work): `AnthropicProvider` already does Opus 5.5 with adaptive thinking, effort medium, caching and fallbacks, but has never run against the real API. It needs a Console key (`ant auth login` is not installed here, and no ANTHROPIC_API_KEY is set): Settings -> provider anthropic -> paste key. The Claude Code subscription can't be used by the panel.

Next steps when resumed: implement 1-5, add tests (SplitCommand, the stub observation), run the non-interactive tests, republish (consider 0.2.1), register the MCP server, update README and CLAUDE.md, commit and push, then tell the user when to test.

## 2026-12-18 · v0.2.0: live mode (Gemini Live), MCP server, freshness check, overlay confirm, drawing tools

What works (115 non-interactive tests pass; publish zip `artifacts/Skywin-0.2.0-win-x64.zip` has `Skywin.App.exe` and `Skywin.Mcp.exe`, both smoke-tested):
- **Live mode** (panel **● Live**): `src/Skywin.Providers/GeminiLiveClient.cs` (WebSocket BidiGenerateContent: setup, 16 kHz mic PCM, JPEG frames, text, tool calls/results, transcripts, go-away + session resumption, sliding-window compression; schemas sanitised for Gemini) and `src/Skywin.Agent/LiveAgent.cs` (mic/frame/tool pumps, echo guard, 0-1000 frame coordinates mapped to screen pixels, silence watchdog nudges once when the model goes quiet after the user speaks, `Trace` event). App: `LiveAudio.cs` (WasapiMicSource + `Skywin.Voice/PcmPlayer.cs` for 24 kHz replies); Tell box sends text; speaking after a takeover pause resumes; transcripts shown under the goal box.
  - Model `gemini-3.8-live` (AUDIO replies only; TEXT modality is rejected). Live models on the key: gemini-3.8-live, gemini-4-live, gemini-3.1-flash-live-preview, gemini-2.5-flash-native-audio-latest.
  - Key: `ProviderFactory.GeminiKey`: Credential Manager `Skywin:gemini` (Settings → Live mode), then GEMINI_API_KEY, then the openai-compatible key when its base URL is Gemini's.
  - Settings: `liveModel`, `liveFps`, `liveEchoGuard`.
  - Benchmark `bench/Skywin.Tasks -- --live [--voice]` (`SKYWIN_LIVE_TRACE=1` prints server events): typed **5/5, median 1.09 s** request→done (step mode with gemini-3.5-flash-lite: 5.3 s). Voice: 2-5/5 depending on run: the model sometimes ends a turn silently after a clear request (watchdog added; not yet measured with it on a quiet desk, because the user was using the PC during the last runs: one run shows "You took control (mouse moved)"). Frames are costly: ~8-12k input tokens per turn.
- **MCP server** `src/Skywin.Mcp` + protocol in `src/Skywin.Agent/McpServer.cs` (stdio JSON-RPC: initialize, ping, tools/list, tools/call; `read_screen` + step-mode tools minus ask_user/done/say/remember; images as MCP image content). The user approves the client on screen at the start, after a takeover pause and after Esc Esc. `claude mcp add skywin -- <path>\Skywin.Mcp.exe`.
- **Shared ToolDispatcher** (`src/Skywin.Agent/ToolDispatcher.cs`) used by step mode, live mode and MCP.
- **Freshness check** (`ExecutorOptions.CheckFreshness`, default on): #id targets re-read just before input (moved → follow and say so; gone/offscreen → refuse "Not done: … look again"); coordinate targets compared with the model's last image (`ScreenObserver.ReferenceFrame`, `Capture/Freshness.cs`). Logged as safety "stale".
- **Drawing tools** (tool schema change): `annotate` shapes circle, box, highlight, arrow, line, label, step; `to_id/to_x/to_y`, `width/height`, `color`.
- **Overlay confirm** (`src/Skywin.Overlay/ConfirmPrompt.cs`): approval card beside the target (outlined), countdown, default deny, no focus steal, hidden from capture. Replaces the old review dialog; `ReviewRequest.Target` carries the place. `tests/e2e/run-e2e.ps1` updated to find it as a top-level window.

Not verified yet (needs a quiet desktop: these tests inject input):
1. Full `dotnet test` (Desktop/Speech categories) and `tests/e2e/run-e2e.ps1` after the review-prompt change.
2. Live mode from the panel with a real microphone and speakers (only the engine and benchmark were run headless).
3. Voice live benchmark with the silence watchdog: `bench/Skywin.Tasks -- --live --voice --runs 2`.

Next step: run 1-3 above on a quiet desktop and fix what they find; then consider barge-in with echo cancellation (Windows communications capture) instead of the half-duplex echo guard, and a cheaper frame policy (crop to the active window, lower resolution) to cut tokens.

## 2026-12-17 · First live-model run: Gemini, 5/5

- Task suite against **gemini-3.5-flash-lite** through the OpenAI-compatible adapter (base URL `https://generativelanguage.googleapis.com/v1beta/openai`): **5/5 tasks succeeded**, median 5.3 s per task, 2.5 s per turn, 5.6k–14.8k tokens per task.
- Gemini notes (free-tier key, 2026-12-17):
  - `gemini-flash-latest` (= gemini-3.8-flash) has a 20 requests/day free quota; it was used up.
  - `gemini-2.5-flash` is no longer available to new users (404).
  - `gemini-3.5-flash` works but thinks for ~25 s per turn: too slow to feel live. `gemini-3.5-flash-lite` answers in 0.7–2.4 s.
  - Gemini 3 streams return `extra_content.google.thought_signature`; the adapter drops it and multi-turn tool use still worked, but Google documents echoing it back. Echo it in `ChatStreamAccumulator` if 400s about missing signatures ever appear.
- Next step: run real everyday tasks (Notepad, a browser form) from the app with this model; add a Gemini preset in Settings.

## 2026-12-17 · M9 benchmarks, packaging, docs: done

What works
- **Task suite** (`bench/Skywin.Tasks`): five tasks, each in its own throwaway window (form fill + submit with review, list pick, slow download with `wait until_text`, type + Ctrl+S, mouse click). Runs with the real safety controller (Esc Esc, takeover pause) and auto-approves reviews (counted). `--scripted` uses a perfect oracle model to measure Skywin's own overhead; without it, the model from settings. Options `--only`, `--runs`, `--settings`.
- **Result (scripted, dev laptop)**: 15/15 runs succeeded, 0.33 s per turn, median 0.45 s per task; the slow-download task finishes 0.4 s after the app's 1.5 s delay.
- **Packaging**: version 0.1.0 in `Directory.Build.props`; `scripts/publish.ps1` makes a self-contained, ReadyToRun build and zip (`artifacts/Skywin-0.1.0-win-x64.zip`, ~86 MB, plus `.sha256`). The published build was launched and its panel came up in 0.6 s. winget manifest templates and steps in `packaging/winget`.
- **CI**: `packaging/github-actions/ci.yml` builds and runs the headless test subset (`Category!=Desktop&Category!=Model&Category!=Speech`, 99 tests) on windows-latest. Not active yet: GitHub refused the push because the token lacks the `workflow` scope; `packaging/github-actions/README.md` has the three commands to enable it.
- **README** rewritten: features, safety, models, install, build, benchmarks, limits.

Fixes found by the benchmark
- Creating a WinForms form on a thread installs a WinForms SynchronizationContext there; on a thread without a message loop every `await` then hangs. Task windows are created only on the UI thread.
- `wait until_text` also polls every 400 ms, because many apps don't raise UIA change events.
- Ticking/unticking a checkbox no longer triggers name-based review ("Subscribe to news"); the button that commits still does.
- A WinForms `AccessibleName` replaces a label's visible text in UIA (worth knowing when reading app trees).

Still open (see earlier entries)
- No run against a live hosted or local model yet. To try it: `ant auth login` (or set `ANTHROPIC_API_KEY`, or paste a key in Settings), then `dotnet run --project src/Skywin.App`, and `dotnet run -c Release --project bench/Skywin.Tasks` for real numbers.
- No realtime live mode; energy VAD; no speculative start on partial speech; rule-based policy only.
- The zip carries Whisper native libraries for x86/arm64 too (could be trimmed).

Next step
1. Run the task suite and a few real tasks (Notepad, a browser form) against a live model; fix what breaks; record success rate and time in the README.
2. Then: GitHub release with the zip, winget submission.

## 2026-12-17 · M8 local models, event-driven waits: done; realtime "live mode": not done

What works
- **Tool schema change** (`ToolCatalog`): `wait` gains `until_text`. It re-reads the screen only when UI Automation reports a change and returns as soon as an element's name or value contains the text (case-insensitive), with what changed while waiting; error result on timeout (default 10 s, max 30 s). Replaces "sleep and look again" for page loads, dialogs and downloads.
- **Local models**: Settings → "Find local models" probes Ollama (11434), LM Studio (1234), llama.cpp (8080) and vLLM (8000) on localhost in parallel (1.5 s timeout each) via `/v1/models`; picking one fills provider, base URL and model. The OpenAI-compatible adapter (M4) does the rest; screenshots go only to models marked as taking images.
- **Per-app memory**: `AppMemory` + `remember` tool (since M4); notes are offered at the start of a task in that app; "Forget app notes" in the panel.
- 128 unit tests.

Not done
- A realtime "live mode" (audio + video frames in, tool calls out, over a WebSocket session) is not implemented. Anthropic has no realtime session API; an OpenAI Realtime adapter would be a separate, sizeable piece and would send screen frames continuously, which conflicts with the privacy defaults. Skywin's "live" feel comes instead from streaming tool calls run as soon as each is complete, UI Automation text instead of images, diffs instead of full screens, and event-driven waits.
- Not tried against a real local model server (none installed here); detection and the adapter are tested against fake HTTP handlers.

Next step
1. M9: `bench/Skywin.Tasks` task-suite runner (scripted and live-model modes, time + success), `dotnet publish` self-contained zip script, winget manifest template, CI workflow (needs the `workflow` scope on the GitHub token to push), README rewrite.

## 2026-12-17 · M6 overlay + teaching mode: done; M7 review gates / injection / per-app policy: done

What works
- **`ScreenOverlay`** (`src/Skywin.Overlay`): one transparent window per monitor (`WS_EX_TRANSPARENT | LAYERED | TOOLWINDOW | NOACTIVATE`, topmost, `WDA_EXCLUDEFROMCAPTURE`). Draws:
  - a banner and a screen-edge frame while a session runs ("Skywin is in control · Esc Esc stops · move the mouse to take over"; orange "Paused · you have control"),
  - a ring that follows the cursor while the agent is in control (rule 7),
  - a blue flash with a label on each action's target just before it runs (150 ms; 1.2 s in dry run, labelled "would …"),
  - `annotate` marks (box, circle, arrow, label) in the accent colour.
- **Teaching mode** (Settings): acting tools are hidden from the model and refused; it circles / points at elements with labels and explains; marks stay on screen after the task until the next one starts.
- **Tests** prove the overlay is drawn (control run with capture exclusion off finds its pixels), is invisible to Skywin's own screenshots (0 pixels with exclusion on), lets hit testing and clicks through to the window below, and covers every monitor.
- **M7**: `DefaultRiskPolicy` + review prompt (default deny on timeout) + `InjectionScanner` (see the M4 entry) + per-app lists in Settings (blocked apps, review-every-action apps). Clicks on Skywin's own windows are refused; Skywin itself is always blocked.
- 126 unit tests; end-to-end script passes with the overlay running (2 turns in 1.3 s including the two 150 ms previews).

Not done (deliberately small scope)
- No model-based safety checker (the policy is rule-based). No "always allow this here" button on the review prompt.

Next step
1. M8: live mode (continuous observation that interrupts the model when the screen changes mid-turn), local models via the OpenAI-compatible adapter (Ollama presets in Settings), per-app memory (done in M4: `AppMemory` + `remember` tool).
2. M9: task-suite benchmark harness, `dotnet publish` zip, winget manifest template, CI workflow, README.

## 2026-12-17 · M5 voice: done (with limits below)

What works (`src/Skywin.Voice`, wired into the panel)
- **Talk**: the 🎤 button or **Ctrl+Alt+Space** (global hotkey) listens for one utterance. The mic opens only then. Partial transcripts appear in the goal box as you speak; when you stop, the final text starts the task. Pressing again cancels.
- **Mid-task redirect by voice**: pressing the hotkey during a task pauses it (human input); what you say goes to `AgentRunner.Redirect` and control goes back to Skywin.
- **Local speech recognition**: Whisper.net (whisper.cpp) with tiny.en / base.en (default) / small.en, downloaded once after asking into `%LOCALAPPDATA%\Skywin\models`. Audio never leaves the PC.
- **End of speech**: `EnergyVad`, 30 ms frames, 240 ms room calibration, adaptive noise floor, ends after 840 ms of quiet; 300 ms pre-roll so the first syllable isn't clipped.
- **Spoken replies**: Windows voices (System.Speech) speak `say` messages and the final summary when the task was started by voice. Stop silences it.
- WASAPI capture via NAudio 3.3's `WasapiRecorder`, downmixed and resampled to 16 kHz mono.
- Measured (tiny.en, CPU): a 2.9 s sentence transcribed in 0.9 s; in the real-time pipeline test, the final text was ready about 0.4 s after the speech ended, with 3 growing partials on the way.
- 124 unit tests (`Category=Model` tests download tiny.en, 75 MB, on first run; skip them with `--filter "Category!=Model"`). End-to-end script still passes.

Limits (be clear about these)
- Never tested with a physical microphone and a human voice from this session; the pipeline is tested by streaming synthesized speech in real time through the same code path (`IAudioSource`).
- The energy detector is fine in a quiet room but not in noise. A neural VAD (Silero; whisper.cpp ships one) is the upgrade path.
- No speculative start: partial transcripts are shown, but the agent starts when you stop talking, not mid-sentence as Skydive does. Pauses longer than 840 ms end the utterance.

Next step
1. M6 overlay: transparent click-through topmost window per monitor (excluded from screen capture) for dry-run previews, `annotate` marks and an "in control" banner; teaching mode uses it.

## 2026-12-17 · M4 step-mode agent: done (scripted model); M7 policy core: done

What works
- **Panel → agent**: type a goal, press Start (or Enter). The panel shows the model's text as it streams, non-acting tool results and errors in the activity feed, and the outcome (turns, actions, time, tokens). "Tell" box sends a mid-task instruction (`AgentRunner.Redirect`) and hands control back. Settings, Start and the goal box lock while a session runs. Minimizing the panel while running pauses (rule 7).
- **Review prompt** (`Dialogs.ReviewAsync`): topmost window with the exact action ("invoke #3 button "Send" in powershell"), the reason, Allow / Deny with a countdown; deny on timeout, close or stop. **ask_user prompt** likewise; answering resumes the session (typing the answer counts as human input and pauses it first).
- **Settings window**: provider (anthropic / openai-compatible), model, base URL, effort, API key (written to Windows Credential Manager, never to the settings file), images, dry run, teaching, mouse speed, review timeout, blocked apps, review-every-action apps. `--settings <path>` runs the app with another settings file.
- **`DefaultRiskPolicy`** (`src/Skywin.Safety`): blocked apps (password managers, credential/UAC UI, Skywin itself, regedit, mmc... editable), review apps; review for buttons named send/reply/post/submit/delete/remove/pay/buy/order/checkout/transfer/uninstall/format/reset...; typing into password fields; Shift+Delete; Win+R / Win+X / Ctrl+Shift+Esc; Enter / Ctrl+Enter / submit in messaging apps or mail/chat windows; launching shells and system tools, script/installer files, non-web URI schemes and `ms-settings:`.
- **`InjectionScanner`** (`src/Skywin.Agent`): flags on-screen text aimed at an AI ("ignore previous instructions", "note to the AI", `<system>`...). The model gets a note that it is untrusted; the user sees a ⚠ line in the activity feed; it is logged as a safety event. Heuristic only: the real defence is that screen text cannot change the goal, policy or permissions.
- **End-to-end** (`tests/e2e/run-e2e.ps1`): starts a scripted OpenAI-compatible model server, a throwaway form and the real app with a temp settings file; drives the panel through UI Automation (no physical input); the model fills a box (`set_value`), presses "Send" (`invoke`) → review prompt → Allow → done. Passes in 0.8 s for 2 turns. Also checks the second turn receives a `view="changes"` diff.
- 117 unit tests pass.

Gotchas found
- UIA lists owned windows (our dialogs) under their owner, not under the desktop root.
- Starting a process with a hidden window style hides its first GUI window too (STARTUPINFO).
- An elevated helper window (tablet driver) can hold the foreground and swallow injected input; `WindowControl.FocusAsync` now falls back to minimize/restore, which activates without an input event.

Not verified
- Still no run against a live hosted model (no key / sign-in / local model server on this machine). To try it: `ant auth login` (or set `ANTHROPIC_API_KEY`, or paste a key in Settings), then `dotnet run --project src/Skywin.App`.

Next step
1. M5 voice: `src/Skywin.Voice` with NAudio WASAPI capture, energy + Silero-style VAD, Whisper.net transcription (model downloaded on first use to `%LOCALAPPDATA%\Skywin\models`), push-to-talk hotkey, partial transcripts into the goal box, `say` via Windows voices.
2. M6 overlay (dry-run previews, annotations, "in control" banner).

## 2026-12-17 · M3 actuation: done; M4 agent core: in progress

What works
- **Actuation** (`src/Skywin.Actuation`): `InputInjector` (tagged `SendInput`: absolute mouse moves with eased steps, clicks, drag, wheel, key chords, Unicode typing in 24-char chunks that re-checks the foreground window before each chunk), `WindowControl` (find / focus / close / shell-open), `UiaElementActions` (invoke, set_value, toggle, select, expand, collapse, focus, scroll-into-view by element id).
- **`ActionExecutor`**: every acting tool call goes acting-check → plan → risk policy (Blocked → error, NeedsReview → `ISafetyGate.ReviewAsync`, default deny) → `CheckpointAsync` (pause/stop) → preview event → dry-run or act → action log → wait for the screen to settle. Clicks on Skywin's own window are refused. Typed text is logged as a character count only.
- **`Elevation`**: detects a foreground window running above our integrity level (Windows silently drops injected input there). The executor tries to bring the target forward, else returns a clear error telling the model to use UIA pattern tools or ask the user.
- **Tool schema** (`src/Skywin.Core/Tools/ToolCatalog.cs`, the single source of the model-facing tools): click, type_text, press_keys, scroll, drag, invoke, set_value, toggle, select, expand, collapse, focus_window, close_window, launch, open (acting); look, list_windows, wait, annotate, clear_annotations, say, remember, ask_user, done. Closed JSON schemas (`additionalProperties: false`). `ToolArgs` validates inputs and rejects truncated JSON from eager streaming.
- **Providers** (`src/Skywin.Providers`): `AnthropicProvider` on the official Anthropic C# SDK (beta messages, `claude-opus-5-5`, adaptive thinking, effort set explicitly, server-side refusal fallback, prompt caching, eager tool-input streaming; assistant turns echoed back verbatim so thinking signatures survive). `ChatCompletionsProvider` for OpenAI-compatible servers (OpenAI, OpenRouter, Gemini's OpenAI endpoint, Ollama, LM Studio, llama.cpp) over SSE. Both emit each tool call as soon as it is complete.
- **Agent loop** (`src/Skywin.Agent/AgentRunner.cs`): observe (full view) → stream a turn, running each tool call the moment it is ready → re-observe and send only the diff (`<screen view="changes">`) → repeat, up to 40 turns. Handles look / list_windows / wait / annotate / say / remember / ask_user / done itself; mid-task `Redirect()`; teaching mode hides and refuses acting tools; auto screenshot when the tree is sparse and the model takes images. Screen text is wrapped in `<screen>` tags and the system prompt says it is data, not instructions.
- `AppMemory` (per-app notes in `%LOCALAPPDATA%\Skywin\memory`, capped and deduped), `SkywinSettings` (`%APPDATA%\Skywin\settings.json`, no secrets), `CredentialStore` (API keys in Windows Credential Manager), `ProviderFactory`.
- 85 tests pass, including a scripted-model agent run that fills a real form via UIA and gets back a `~` diff, teaching mode, ask_user + redirect, cancellation, wire-format tests for both providers and a Credential Manager round trip.

Gotchas found
- An elevated window in the foreground (here, a tablet driver's window) makes `SendInput` "succeed" while Windows drops the input. Desktop tests now take the foreground for their own window first and fail with a clear message if they can't.
- UIA event handler removal can block if called from the thread that is receiving events; the change watcher now adds and removes handlers on its own MTA thread, with a bounded wait on dispose.
- Opus 5.5 rejects forced `tool_choice` and assistant prefill, so neither is used.

Not verified
- No live model call has been made: this machine has no API key, Anthropic sign-in or local model server. The Anthropic adapter is compile-checked against the SDK and its stream folding is unit-tested; the OpenAI-compatible adapter is tested against a fake HTTP handler.

Next step
1. Wire the App panel: goal box → `AgentRunner`, model text and tool results in the activity feed, review prompt (Allow / Deny, countdown, deny on timeout), ask_user prompt, settings window (provider, model, base URL, effort, dry run, teaching, API key → Credential Manager).
2. Then M5 voice.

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
