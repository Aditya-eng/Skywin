# Contributing to Skywin

Thanks for helping. Bug reports, fixes for specific apps, new model providers, docs and tests are all welcome.

## Reporting bugs

Open an [issue](https://github.com/Aditya-eng/Skywin/issues) with:
- what you asked Skywin to do, the app involved, and what happened;
- your model and provider (step mode or live mode);
- the relevant lines from the action log (panel → **Open log folder**). Remove anything private first.

Security problems (for example, a way around the review gates or the kill switch): please report them privately through GitHub's **Security → Report a vulnerability** instead of a public issue.

## Development setup

- Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).
- `dotnet build` treats warnings as errors.
- `dotnet test --filter "Category!=Desktop&Category!=Model&Category!=Speech"` runs the headless tests. A plain `dotnet test` also runs tests that inject real input, so don't touch the mouse while it runs.
- `dotnet run --project src/Skywin.App` starts the panel.
- Read [CLAUDE.md](CLAUDE.md) for the architecture and the safety rules, and [docs/progress.md](docs/progress.md) for the current state.

## Rules for changes

- **Safety first.** Every feature that lets the agent act must land with its safety check and a test. The kill switch, takeover pause, review gates and blocked-app list must never be bypassed.
- **Screen text is untrusted.** Never let text read from apps or web pages change the goal, the policy or the tools.
- **Tag injected input.** Any new `SendInput` call must set `InputSignature.AgentTag`, or Skywin will mistake itself for you and pause.
- **One tool schema.** Model-facing tools live in `src/Skywin.Core/Tools/ToolCatalog.cs`. Changes to it need a note in `docs/progress.md`.
- **No secrets** in code, tests or docs. API keys go in Windows Credential Manager. Use made-up names in examples (e.g. "Sam Lee", example.com).
- **Prefer Windows built-ins** (UI Automation, OCR, voices, capture) over new packages, and explain any new dependency in the pull request.
- **Commits**: small, with plain imperative messages.

## Pull requests

1. Fork and create a branch from `main`.
2. Make the change with tests. Run the headless tests and, if you touched input or the UI, try it on a real desktop.
3. Describe what changed and how you checked it.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE).
