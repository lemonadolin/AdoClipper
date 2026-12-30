<p align="center">
  <img src="screenshots/icon.png" width="112" alt="AdoClipper icon">
</p>

<h1 align="center">AdoClipper</h1>

<p align="center">
  A small, friendly game clipper and screen recorder for Windows 10/11 (64-bit).<br>
  Save the last 30 seconds with one key. Cut it. Keep it under your size limit. Nothing leaves your PC.
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-5B8DEF?style=flat-square">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10-7C3AED?style=flat-square">
  <img alt="UI" src="https://img.shields.io/badge/UI-Avalonia%2011.3-FF69B4?style=flat-square">
  <img alt="Status" src="https://img.shields.io/badge/status-preview-F59E0B?style=flat-square">
  <img alt="Telemetry" src="https://img.shields.io/badge/telemetry-none-22C55E?style=flat-square">
</p>

![AdoClipper Home](screenshots/home.png)

AdoClipper runs quietly while you play. In **Clip Mode** it keeps the last few minutes of play in a rolling buffer on your disk. Press **F8** and the last 30 seconds are saved as a video, without stopping your game. In **Record Mode** it records the screen like a normal recorder. A small **Rewind Peek** card shows where the saved clip starts, and **F9** reaches 30 seconds further back.

---

## Features

- **Clip Mode (pink)** — rolling disk buffer, **F8** saves the last 30 seconds (or 1, 2, 3 or 5 minutes).
- **Record Mode (cyan)** — full recording, start and stop with **F7**.
- **Rewind Peek** — a small card shows the first frames after a save. Press **F9** while it is up to grab 30 seconds more. The card never takes focus and is hidden from your capture.
- **Strict size limit** — a saved clip is never bigger than the limit (25 MB by default, 1 MB = 1,000,000 bytes). If the clip fits, it is saved in about a second with no re-encode. If not, AdoClipper lowers the bitrate, picks a resolution and frame rate that still look good, and tells you the quality rating. As a last step it shortens the clip from the start and keeps the newest part.
- **Editor** — cut any part (also the middle), merge clips, undo/redo, crop, speed, captions, blur, zoom, GIF and PNG export. "Fast" copies without re-encoding; "Precise" re-encodes frame by frame.
- **Library** — thumbnails, search, sort, favourites, tags, rename, copy, delete to the Recycle Bin, "Show in folder".
- **Gentle on your PC** — disk buffer by default, 2 FFmpeg threads, low process priority, lazy thumbnails, light proxy preview in the editor.
- **Private by design** — no account, no telemetry, no uploads, no ads. It never injects into games, never hooks rendering, never reads game memory and installs no drivers.

## Screenshots

All screenshots are from the packaged `AdoClipper.exe` running with a synthetic test capture. They are not mock-ups.

| | |
|---|---|
| **Home** — mode toggle, one big save button, recent clips<br>![Home](screenshots/home.png) | **Clips** — library with thumbnails, tags and quick actions<br>![Clips](screenshots/clips.png) |
| **Editor** — light proxy preview, in/out points, middle cuts<br>![Editor](screenshots/editor.png) | **Settings** — folders, file names, clip length, size limit<br>![Settings](screenshots/settings.png) |
| **Help** — one-minute guide and common questions<br>![Help](screenshots/help.png) | **First-run wizard** — 9 short steps and a test clip<br>![Wizard](screenshots/wizard.png) |

## Download

Get the latest app from the [**Releases**](../../releases/latest) page:

| Asset | What it is |
|---|---|
| `AdoClipper-Complete-Windows-x64.zip` | `AdoClipper.exe` (self-contained, no .NET install needed), `ffmpeg\` with `ffmpeg.exe` and `ffprobe.exe`, docs, screenshots and full source (about 118 MB) |
| `Source code (zip)` | The repository at the release tag |

## Install on Windows

1. Extract `AdoClipper-Complete-Windows-x64.zip` into its own folder, for example `C:\AdoClipper\`. Keep the `ffmpeg` folder next to `AdoClipper.exe`.
2. Start `AdoClipper.exe`. If SmartScreen warns (the exe is not code-signed), choose **More info → Run anyway**.
3. The welcome wizard walks you through the save folder, save key, clip length, size limit, microphone and an encoder check, then records a test clip. About one minute.

FFmpeg 9.1 is included in the ZIP (`ffmpeg\ffmpeg.exe` and `ffmpeg\ffprobe.exe`), so you do not need to download or install anything else. If you already have FFmpeg in another place, AdoClipper also looks next to itself, in `tools` and `tools\ffmpeg`, on `PATH`, and where the `ADOCLIPPER_FFMPEG_DIR` environment variable points.

## Quick start

1. **Clip Mode** is on when the app starts. It fills a rolling buffer on disk.
2. Play your game. Press **F8** (or the big pink button). The clip is saved and Rewind Peek shows where it starts.
3. Open **Clips** to find everything. Press **Open in editor** to cut it.
4. Switch the big toggle to **Record Mode** and press **F7** to start or stop a full recording.

### Hotkeys

| Key | Action |
|---|---|
| **F8** | Save a clip in Clip Mode (your chosen length, 30 seconds by default) |
| **F10** | Save the last 2 minutes |
| **F11** | Save the last 5 minutes |
| **F9** | While the Rewind Peek card is up: grab 30 seconds more, again and again |
| **F7** | Start or stop a recording (Record Mode) |
| **F6** | Add a bookmark while recording |

All keys can be changed in the first-run wizard or in Settings. Hotkeys still reach your game by default — the key listener only reacts to the keys you set.

### How the size limit works

The limit is strict. A file over the limit is never kept.

1. **Fits as recorded?** The clip is copied without re-encoding — fast and no quality loss.
2. **Too big?** The bitrate is lowered, with the best resolution and frame rate that still look okay. The result shows a rating: *Great*, *Good*, *Okay* or *Blurry*.
3. **Still too big?** The bitrate is lowered again, then the clip is shortened from the start (the newest part is kept) and AdoClipper tells you exactly what it did.

Settings shows a live line such as `30 s at 25 MB → about 720p60, Good`, so you can see the trade-off before you play.

## Privacy and safety

- Everything stays on your PC. No account, no telemetry, no uploads, no ads.
- AdoClipper uses only normal Windows capture, audio devices and key-state reading.
- Competitive games: check their rules about recording and clips. No tool can promise "anti-cheat safe".
- Deleting a clip uses the Windows Recycle Bin by default.

## Build from source

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and FFmpeg on the machine for the tests.

```powershell
# Restore and publish a self-contained single-file Windows x64 exe
dotnet publish src/AdoClipper.App/AdoClipper.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -o publish
```

The exe appears in `publish\AdoClipper.exe` (about 47 MB). It needs no .NET install on the target PC.

```powershell
# Run the tests (xUnit). Set ADOCLIPPER_TEST_FFMPEG to the folder with ffmpeg/ffprobe if it is not on PATH.
dotnet test tests/AdoClipper.Tests/AdoClipper.Tests.csproj -c Release

# Optional: the full 20-combination size-limit matrix (slow)
$env:ADO_FULL_MATRIX = "1"; dotnet test tests/AdoClipper.Tests/AdoClipper.Tests.csproj -c Release
```

## Project structure

```
src/
  AdoClipper.Core/      Engine: capture, buffer, save, record, size math, editor, library, settings, hotkeys
  AdoClipper.App/       Avalonia 11 desktop UI: pages, wizard, Rewind Peek card, theme, mascot
tests/
  AdoClipper.Tests/     xUnit tests: size matrix, buffer and save, record, editor, peek, units
assets/fonts/           Quicksand and Baloo 2 fonts with their SIL OFL licences
screenshots/            Screenshots taken from the packaged exe
docs/                   Extra documents (see below)
```

Main documents:

| Document | Content |
|---|---|
| [`docs/TEST_REPORT.md`](docs/TEST_REPORT.md) | What was verified, how, and with which numbers |
| [`docs/REAL-PC-CHECKLIST.md`](docs/REAL-PC-CHECKLIST.md) | 15-minute test list for a real Windows PC |
| [`docs/KNOWN_ISSUES.md`](docs/KNOWN_ISSUES.md) | Honest limits and small flaws |
| [`docs/PROGRESS.md`](docs/PROGRESS.md) | Build log, decisions, bugs found and fixed |

## Verification status

AdoClipper was built and tested in a Linux sandbox (Wine + synthetic capture + Windows FFmpeg 9.1). Be aware of what that does and does not prove:

| Area | Status |
|---|---|
| Core engine, size limit, editor, library, settings | **Verified** by automated tests (xUnit) and sandbox runs |
| UI pages, wizard, save flow, error messages | **Verified** in the sandbox under Wine; screenshots above are from that run |
| Real screen capture (GDI), game sound (WASAPI loopback), microphone | **Not yet verified on real Windows** |
| Intel Quick Sync / NVIDIA / AMD hardware encoders | **Not yet verified on real Windows** |
| Hotkeys inside games, Rewind Peek exclusion and look | **Not yet verified on real Windows** |
| Memory and CPU targets, 2-hour soak test | **Not yet verified on real Windows** |

If you run it on Windows, [`docs/REAL-PC-CHECKLIST.md`](docs/REAL-PC-CHECKLIST.md) tells you what to check and how.

## Fonts and licence

- UI fonts: **Quicksand** and **Baloo 2**, both under the SIL Open Font License. Licence texts are in `assets/fonts/`.
- FFmpeg 9.1 essentials is a separate program under GPLv3. It is included in the release ZIP only (`ffmpeg\`, with its licence and source offer) and is not part of this repository.
- No open-source licence has been chosen for the AdoClipper source code yet.
