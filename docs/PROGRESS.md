# AdoClipper — build progress

Last updated: 2026-12-30 (sandbox: Linux, no root, no real Windows PC).

## Plan (written at the start)

| Phase | Goal | State |
|---|---|---|
| 0 | Toolchain, Wine, "hello window" .exe | Done |
| 1 | Core engine: capture (real + fake), audio, disk ring buffer, one save key, save to folder, basic Rewind Peek | Done |
| 2 | Modes, strict size limit, Split/Stop/Compress, crash recovery, disk guard | Done |
| 3 | UI and animations, mode toggle, wizard, Performance page | Done (built, rendered under Wine, see "not verified") |
| 4 | Library and editor | Done (engine tested; UI rendered under Wine) |
| 5 | Extras | Partly done (see below) |
| 6 | Hardening, RAM soak, packaging, docs | Packaging + docs done; **RAM soak and 2 h soak NOT run** (not possible in this sandbox) |

## Phase 0 — setup
- .NET SDK **10.0.405** installed outside the project (`$HOME/ado-tools/dotnet`). NuGet cache also outside.
- Wine **12.0-rc2** (Kron4ek build) + Xvfb + xdotool extracted outside the project. No root, so a user+mount namespace wrapper starts Xvfb and runs Wine on display `:99`.
- "Hello window" Avalonia 11.3.9 (`net10.0`, win-x64) ran under Wine and was checked with a screenshot.
- Tools, downloads, FFmpeg builds, test footage and the Wine prefix all live **outside** the workspace (`$HOME/ado-tools`, `/tmp`). The workspace holds source, docs and delivery files only.

## Phase 1–2 — engine (`src/AdoClipper.Core`)
- `Capture.cs`: real Windows capture uses FFmpeg `gdigrab` (desktop/region/window) and `dshow` audio; fake capture uses `testsrc2` + a drawn running timestamp + `sine` audio. Every capture runs through the same FFmpeg argument builder.
- `ClipBuffer.cs`: rolling segments (`seg_%06d.mkv`, keyframe every segment) under `<data>/buffer/clip/run_NNN/`. Disk by default, RAM option with hard cap (default 512 MB, max 2048). Old segments deleted by window length; free-disk guard pauses and resumes.
- `SaveEngine.cs`: join by stream copy first; if over the limit, re-encode with the bitrate from `SizeMath.Plan`, retry factors 1.0 / 0.82 / 0.66, then shorten from the start up to 4 rounds. Writes to a work file, checks the real byte size after moving, deletes anything that is still over the limit. Never overwrites; unique names; allowed-character cleaning.
- `SizeMath.cs`: `video_bitrate = (limit_bytes × 8 × 0.95 ÷ seconds) − audio_bitrate`, 1 MB = 1,000,000 bytes, quality rating Great/Good/Okay/Blurry (enum order fixed to Blurry=0 … Great=3), priority Balanced/Sharpness/Smoothness.
- `RecordEngine.cs`: MKV segments in `sessions/<id>/run_NNN/` + a JSON journal. Stop → join by copy. Size limit off by default; Split / Stop / Compress strategies. Crash recovery on next launch. Bookmarks.
- `RewindPeek.cs` + `RewindPeekWindow.cs`: 3 frames decoded at 0 s, +1 s, +2 s at low priority from the planned start; card is a no-activate, click-through, topmost window; on Windows it calls `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`. If the call fails, the card stays off and the toast/sound fallback is used. "Grab more" extends backwards and replaces the old file only after the new one saved.
- `Hotkeys.cs`: polling `GetAsyncKeyState` on Windows (no injection, no hooks that block keys); single keys, F-keys, numpad, mouse side buttons; holding a key fires once; warning list for common game keys.
- `Editor.cs`: ranges (cut start/end/middle), merge, Precise (re-encode, frame accurate) and Fast (stream copy, keyframe snap), crop (with 9:16), speed/slow motion, volume, fades, captions, blur boxes, zoom, GIF, PNG still, and size-limited export. Never edits the original.
- `Library.cs`: scan folders, sidecar `.adoclip.json`, fav**orites/tags**, search/sort/filter, lazy thumbnails with cache cap 200 MB, recycle-bin delete (Windows).
- `Performance.cs`, `SingleInstance.cs`, `SessionController.cs`, `Settings.cs` (atomic JSON, defaults on corruption), `Naming.cs`, `Log.cs` (rotating log).

## Phase 3–4 — app (`src/AdoClipper.App`, Avalonia 11.3.9)
- Built mostly in C# with styles in `App.axaml` (fewer XAML compile risks).
- Fonts bundled: Quicksand (Medium/Bold) and Baloo 2 ExtraBold, OFL licences in `assets/fonts/`.
- Pages: Home (mode toggle, Ado mascot, one big save button, recent clips), Clips / Recordings (library grid), Editor, Settings (with Self-test + diagnostics export + live "30 s at 25 MB → about 720p60" preview), Performance (live memory, buffer, FFmpeg count, encoder, advice), Help. Wizard: 9 steps including a real test clip.
- Themes: Plum Night (dark) and Strawberry Milk (light). Theme switch rebuilds the page.
- App icon drawn in code (256 px PNG in `Assets/adoclipper.ico`).

## Decisions taken (small ones)
- Clip buffer disk cap is no longer derived from the clip size limit (that made tiny size limits shrink the buffer). The rolling window + free-disk guard bound the buffer.
- FFmpeg work folders go under the app data folder (`WorkDirs`), not the system temp folder (FFmpeg could not reach the Windows temp path under Wine).
- Library probes files that have no sidecar (moved-in clips) on a worker thread, so their length shows up.
- Checkboxes that had no working code behind them were **removed**: tray icon / close to tray / start minimized / start with Windows / pause on battery / block hotkey from game. They were extras, not must-haves.
- FFmpeg for Windows (gyan.dev 9.1 essentials, GPLv3): `ffmpeg.exe` alone is **110 MB**, too big for the old 20 MB ZIP parts, so the first delivery did not include it. After a user report (wizard step 7: "Program not found: ffmpeg.exe"), the limit was already lifted, so FFmpeg 9.1 is now **bundled in the release ZIP** under `ffmpeg/` next to `AdoClipper.exe` (with its licence). It is still not in git. The app looks next to the exe, in `ffmpeg`, `tools`, `tools\ffmpeg`, in `ADOCLIPPER_FFMPEG_DIR` and on `PATH`.

## Extras — state
- Done: hotkey rebinding incl. screenshot + mute-mic keys; game profiles (data model + config), save sound + toast, favourites/tags/rename, both-mode buffer during recording, low-impact switch, theme switch, diagnostics export.
- Not built (therefore hidden, not shown as fake buttons): tray icon, start with Windows, start minimized, battery pause, per-app audio, microphone noise suppression / push-to-talk / level meter, webcam corner, click highlights, controller hotkeys, weekly highlights / montage, accent colour picker, translation framework, HDR tone-map, per-game auto-detection.

## Bugs found by testing and fixed
- QualityRating enum was upside-down → reordered.
- Real Windows report (screenshot of Home): toast "The capture stopped unexpectedly. AdoClipper is restarting it now." kept coming back. The capture process ran with no redirected stderr, so the log had only the exit code and no FFmpeg message. Fix: `FfmpegCaptureSession` now reads FFmpeg's stderr, logs every line (`ffmpeg capture: ...`), keeps the last lines, and `SessionController` puts the last error into the toast and the log together with the exit code and the uptime. The restart loop now stops after 3 quick exits (under 15 s each) instead of restarting forever, and the old dead session is disposed. `StopAsync` can now use the "q" key because capture no longer passes `-nostdin`.
- FFmpeg 9 removed `-vsync` → use `-fps_mode cfr`.
- Crash journal missing enum converter → added.
- Fast editor cut used `-ss/-to` before `-i`; with stream copy `-to` behaved as a duration → use `-ss X -i src -t (end-start)`; test footage now has keyframes every second (`-g 30`) so snap is ≤ 1 s.
- Zoom expression used `between(t,…)` (not a zoompan variable, commas split by filter parser) → `between(in/fps\,start\,end)`.
- Save failed under Wine because FFmpeg could not open the work file in the .NET temp path → work folders moved under app data (`WorkDirs`).
- Startup splash hung after adding library probing: blocking the UI thread on an async probe deadlocked → probe on a worker thread.
- Editor page layout squeezed the right column (overlapping buttons) → single column: preview, panels, timeline.
- Tofu glyphs in Editor (◀ ▶ × →) → plain text.
- Wizard body was blank → render in constructor + log failures.
- Settings: removed the fake checkboxes listed above.

## Test state (final run `/tmp/test9.log`)
71 tests: **70 passed, 0 failed, 1 skipped** (the 20-combination size matrix, gated by `ADO_FULL_MATRIX=1`, not run).
