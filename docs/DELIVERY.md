# AdoClipper — delivery

Checked on 2026-12-30. Workspace total: **84 MB** during the build (one combined app ZIP + source ZIP); no `bin/`, `obj/` or `publish/` folders are inside the project. Tools, FFmpeg builds, Wine, test recordings and caches all live outside it.

## Where things are

- **GitHub repository:** https://github.com/lemonadolin/AdoClipper
- **Release with the app ZIP:** https://github.com/lemonadolin/AdoClipper/releases/latest
- **Workspace:** the same files, unpacked, plus the ZIPs.

## Files in the repository

| Path | What it is |
|---|---|
| `README.md` | Project page: features, screenshots, install, hotkeys, build steps, honest test status |
| `docs/TEST_REPORT.md` | What was verified, how, and with which numbers |
| `docs/REAL-PC-CHECKLIST.md` | 15-minute test list for a real Windows PC |
| `docs/KNOWN_ISSUES.md` | Honest limits and small flaws |
| `docs/PROGRESS.md` | Build log, decisions, bugs found and fixed |
| `docs/DELIVERY.md` | This file |
| `screenshots/` (7 PNG) | `icon.png` (256×256), `home.png`, `clips.png`, `editor.png`, `settings.png`, `help.png`, `wizard.png` (1600×900) — retaken from the packaged exe under Wine with the synthetic test capture, mouse parked away from the UI |
| `src/AdoClipper.Core/` | Engine: capture, buffer, save, record, size math, editor, library, settings, hotkeys |
| `src/AdoClipper.App/` | Avalonia 11.3.9 desktop UI: pages, wizard, Rewind Peek card, theme, mascot, icon |
| `tests/AdoClipper.Tests/` | xUnit tests |
| `assets/fonts/` | Quicksand and Baloo 2 fonts with their SIL OFL licence texts |

## Workspace ZIPs (not in git — `.gitignore` excludes `*.zip`)

| File | Size (bytes) | What it is |
|---|---:|---|
| `AdoClipper-Complete-Windows-x64.zip` | 123,870,148 | **Single combined app ZIP (118.1 MiB).** `AdoClipper.exe` (47,634,288 bytes, self-contained win-x64, .NET 10, Avalonia 11.3.9, no .NET install needed), `ffmpeg/` (FFmpeg 9.1 essentials from gyan.dev: `ffmpeg.exe`, `ffprobe.exe`, licence, readme), `README.txt`, `README.md`, `docs/`, `screenshots/`, `src/`, `tests/`, `assets/`. Also uploaded as a GitHub Release asset. |
| `AdoClipper-Source.zip` | 394,909 | Source-only ZIP from the first delivery (same source, older docs layout). Superseded by the repository and the combined ZIP. |

The workspace limit was lifted, so the app ships as **one ZIP**. The three split parts and `REJOIN.txt` were removed. The ZIP opens as a normal zip; no joining needed.

## Not in the delivery (on purpose)

- **FFmpeg for Windows is now inside the release ZIP** (`ffmpeg/ffmpeg.exe` 110,590,976 bytes and `ffmpeg/ffprobe.exe` 110,374,912 bytes, gyan.dev 9.1 essentials, GPLv3, licence and readme included). It is not in git: the repository holds source only and the ZIP adds FFmpeg at release time.
- **Tools and caches**: .NET SDK, NuGet cache, Wine prefix, Linux FFmpeg test build, test recordings — all outside the workspace.
- **No secrets** are in any file, commit or ZIP.

## Honest status in one line

The engine, size-limit math, buffer, save, record, editor export paths and UI were built and tested on Linux with a synthetic capture; the packaged exe saved real 30.00 s clips at about 9.9–10.1 MB under the 25 MB limit under Wine. Real Windows capture, audio, Quick Sync, in-game hotkeys, the Rewind Peek card on Windows and the RAM targets are **UNVERIFIED ON REAL WINDOWS** — use `docs/REAL-PC-CHECKLIST.md`.
