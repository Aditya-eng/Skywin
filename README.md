# Skywin

Open-source Windows agent that operates your PC in real time from voice or text: it reads the screen, clicks, types and moves between apps while you watch, and you can take over at any moment.

> Status: early development. The safety layer (kill switch, takeover detection, local action log) is in place; the agent itself does not act yet. See [CLAUDE.md](CLAUDE.md) for the design and milestones and [docs/progress.md](docs/progress.md) for where things stand.

## Safety first

- **Esc Esc** stops everything instantly.
- **Move the mouse or press a key** and the agent pauses; only you can resume it.
- Every action is written to a log **on your PC only** (`%LOCALAPPDATA%\Skywin\logs`), which you can open or delete from the app.
- Skywin never asks for admin rights.

## Build and run

Requires Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`).

```powershell
dotnet build
dotnet test                                   # all tests (needs an interactive desktop)
dotnet test --filter "Category!=Desktop"      # skip tests that install real input hooks
dotnet run --project src/Skywin.App
```

## Licence

MIT
