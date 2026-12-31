# TickRate

Automatic Windows time tracker for game developers, programmers, and digital artists. Runs quietly in the system tray, opens a local dashboard at `http://localhost:5142`, and stores everything locally in SQLite.

> Heads up: I built this for myself with help from AI. If you dislike AI or prefer not to use AI-assisted projects, feel free to skip it.

## Download

Grab the latest `TickRate.exe` from the [Releases](https://github.com/AlphaMakesGames/tickrate-releases/releases/latest) page.

- Windows 10/11 (64-bit)
- No installer or .NET runtime required — just place `TickRate.exe` in a writable folder (e.g. `Documents\TickRate`) and run it.
- Enable **Start with Windows** in the tray menu or Settings to launch automatically.

> Since the executable isn't code-signed, Windows SmartScreen may show a warning on first launch. Click **More info → Run anyway**, or verify the SHA-256 hash attached to each release / build it yourself from source below.

## What it tracks

- **Game projects:** Automatically detects open Unity, Unreal Engine, Godot, and GameMaker projects and attributes editor, code, terminal, art, audio, and browser time to the active project.
- **Standalone tools:** When no game engine is running, tracks work in VS Code, Visual Studio, Rider, Blender, Maya, ZBrush, Aseprite, Photoshop, Krita, GIMP, Substance Painter, FMOD, REAPER, FL Studio, Ableton Live, and Audacity.
- **Idle rollback:** Automatically discards time when you step away from your keyboard and mouse (configurable in Settings, default 5 minutes).

## Updates

TickRate checks this repository for new releases automatically and prompts you inside the dashboard when an update is ready.

- Only the executable is replaced (verified with SHA-256 and PE header check before swapping, with automatic rollback).
- Your history, projects, streaks, and FriendCode live separately in `%LocalAppData%\TickRate\tracker.db` and are never deleted or overwritten.

## Data & Privacy

All tracking records are stored locally in `%LocalAppData%\TickRate\tracker.db`. You can export everything anytime as JSON or CSV from Settings.

Leaderboards and public profiles sync anonymously using a generated FriendCode (`TR-XXXX-XX`). No email, account, window titles, file names, or project paths are uploaded.

## Building from source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (or newer) on Windows.

```powershell
# Run tests
dotnet test tests/TickRate.Tests.csproj

# Publish standalone single-file executable
dotnet publish src/TickRate.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```
