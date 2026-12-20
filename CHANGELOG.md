# Changelog

All notable changes to Skywin. Dates are when the version was finished. The detailed development log is in [docs/progress.md](docs/progress.md).

## 0.5.4 (2026-12-21)

- **Show the overlay in screen recordings.** New option, in the tray menu and in Settings: "Show overlay in screen recordings". It lets OBS, Xbox Game Bar and Snipping Tool capture Skywin's banner, screen frame, cursor ring, drawings, cards, control bar and confirm prompts. It is off by default, and then they stay hidden from every capture as before. Skywin's own screenshots and on-screen text reading still leave the overlay out: it is hidden for the moment of each capture, a frame or two.

## 0.5.3 (2026-12-20)

- **Skywin no longer talks.** Replies and answers are shown as text (on screen and in the panel), in step mode and in live mode. Turn on Settings → "Speak replies out loud" to hear them again.
- **The plan works in the background.** Skywin still plans before acting and follows the plan, but no longer shows it on screen; it is listed in the panel. Turn on Settings → "Show the plan on screen" for the corner card and the step on the control bar.

## 0.5.2 (2026-12-20)

- **Plans before acting.** Every task starts with a short numbered plan, made with one extra model call before anything moves (Settings → "Plan the steps before acting", on by default). The plan shows in the corner of the screen and on the control bar ("Step 2/5 · …"), and the agent marks each step as it starts it. If one step takes six actions it is told to re-plan or ask instead of trying things at random.
- **No made-up links.** A web address with an ID that never appeared on screen or in the request (a "remembered" video link) is refused instead of opened.
- **click_text no longer clicks the wrong "more"**: a short query found only inside a longer label (Brave's "Control your music, videos, and more" for YouTube's "...more") is a weak match and is never clicked on its own. A button that moves while the page scrolls is found again by name instead of clicking whatever is now under its old spot.
- Counting always uses `count_text` (the browser's find bar counts the whole page and gave 21 instead of 20).
- The panel says when it is waiting out the model's rate limit instead of looking stuck.

## 0.5.1 (2026-12-20)

- **Talk works without downloading anything.** Push-to-talk can now use:
  - **Gemini** speech recognition (the default when you have a Gemini key): the same free key, about 2 s per sentence, any language;
  - **Windows'** built-in recognizer (offline, nothing to download);
  - **Whisper** as before (offline, one-time download from Hugging Face, now only when you pick it or nothing else is available).
- Choose it in Settings → Speech recognition (auto, gemini, windows, whisper).

## 0.5.0 (2026-12-20)

Skydive core-feature parity.

- **Gemini by default**: new installs use Gemini 3.5 Flash-Lite (free tier). One Gemini key serves step mode and live mode.
- The release zip no longer includes the MCP server; it stays in the source (`scripts/publish.ps1 -WithMcp`) and will ship later.

- **On-screen answers**: new `show_text` tool. Replies and answers appear in a card on top of everything that you can select, copy and close with ×. Colours follow your request ("white on navy") and stay for later cards.
- **On-screen control bar** with Pause/Resume and Stop. Clicks pass through it while Skywin works; moving the mouse pauses Skywin and makes the buttons clickable.
- **Ctrl+Alt+Enter** opens the panel with the cursor in the task box.
- **Custom instructions**: standing preferences sent with every task (they never override the safety rules).
- **Action speed** setting: deliberate, balanced or fast.
- **Live mode**: mute the mic to type instead (button or Ctrl+Alt+Space), plus a reminder every 15 minutes.
- **Kill switch**: Esc twice within 1 s (was 500 ms).
- "Show me where…" and "how do I…" point things out instead of doing them.
- `clear_annotations` also removes on-screen text. (Tool schema changed.)

## 0.4.0 (2026-12-20)

- `count_text` and `read_text`: read a whole page, transcript or document, including off-screen parts, by section, with exact word counts.
- `list_bookmarks`, and `launch` with `url` and `private`.
- A glimpse of what is just below the visible part of a page; `click_text` scrolls to off-screen matches.
- Older screens are trimmed from the conversation, and rate limits are waited out.
- Both test goals (newest-video word count; private window with a random bookmark) pass end to end with Gemini Flash-Lite in 6–19 s.

## 0.3.0 (2026-12-19)

- `click_text` / `find_text` look across all visible windows and their pixels (Windows OCR), front window first, and ask when several things match.
- The browser you name always wins. Open a browser profile by name or email.
- Fixed a COM registration crash. The panel shows its version and warns about newer builds.

## 0.2.2 (2026-12-19)

- Fixed "Operation timed out" on slow windows. Reads retry with per-app adaptive limits within a 60 s budget.

## 0.2.1 (2026-12-18)

- The panel minimises when you switch windows or when it covers a target.
- UI Automation timeouts no longer end sessions.
- The MCP server skips the client's own terminal.

## 0.2.0 (2026-12-18)

- **Live mode** with Gemini Live: talk to Skywin and it acts while you speak.
- **MCP server** (`Skywin.Mcp.exe`).
- Freshness check before every action, an approval prompt next to the target, and drawing tools.

## 0.1.0 (2026-12-17)

- Step-mode agent with Anthropic, OpenAI-compatible and local models.
- UI Automation perception, tagged input, kill switch and takeover pause.
- Review gates, prompt-injection flagging, per-app lists.
- Voice with local Whisper, overlay and teaching mode, per-app memory, benchmarks and the portable zip.
