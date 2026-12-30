# AdoClipper — test report

Date: 2026-12-30. Environment: Linux sandbox (no root), .NET SDK 10.0.405, Wine 12.0-rc2 (Kron4ek), Xvfb 1600×900, Avalonia 11.3.9, FFmpeg master build (BtbN, Linux) for automated tests and gyan.dev 9.1 essentials (Windows) for the Wine app run.

## 1. Verified in sandbox

### Automated tests (xUnit, `tests/AdoClipper.Tests`, final run)
Re-run after the capture diagnostics change (2026-12-30, later in the day): **71 tests: 70 passed, 0 failed, 1 skipped** — same result, no new failures.

**71 tests: 70 passed, 0 failed, 1 skipped.** The skipped one is the full 20-combination size matrix (needs `ADO_FULL_MATRIX=1`, not run). Run takes about 4–5 minutes; FFmpeg is real, capture is the synthetic test source.

Covered and passing:
- **Size math:** bitrate formula at 25 MB / 30 s ≈ 6.3 Mbps, 1 min ≈ 3.2 Mbps, 5 min ≈ 0.63 Mbps; 1 MB = 1,000,000 bytes; rating thresholds; resolution/FPS choices for Balanced/Sharpness/Smoothness; no upscale past source.
- **Settings:** defaults, atomic save/load, corrupted JSON falls back to safe defaults, validation clamps.
- **Naming:** illegal characters removed, never overwrite (unique names), template placeholders, subfolders, missing/read-only folder falls back with a warning.
- **Ring buffer:** rotation and wrap-around keep the window (window 7 s, 9 s run → ~7 s kept, oldest segments deleted), disk and RAM modes, RAM cap honoured.
- **Save:** right-after-start save returns what exists and says "Only N s was in the buffer"; two quick presses save two different files; disk-copy path is fast and not re-encoded; under-limit re-encode stays under the limit; an impossible 60 KB limit either shortens from the start or refuses with "TooBig" — no oversized `.mp4` is left in the folder; grab-more extends backwards, keeps the end, replaces only on success.
- **Size limit tests that ran:** 25 MB, 0.7 MB (re-encode, file ≤ limit), 0.06 MB for 6 s (shortened / refused, nothing over limit in the folder). Confirmed with real byte sizes and ffprobe.
- **Record Mode:** start/stop produces a playable file with audio; Split parts each under the limit; Stop at limit stops safely; crash recovery finds a session and produces a playable file; second app instance does not break the first buffer.
- **Mode switching:** switching Clip → Record does not discard the buffer.
- **Disk guard:** free-space check runs and reports without hiding errors.
- **Encoder detection:** runs a real test encode (software x264 found OK; hardware encoders correctly reported unavailable in the sandbox).
- **Editor:** cut start and end in Fast mode (stream copy, keyframe snap, no re-encode, original SHA-256 unchanged); cut the middle in Precise mode and join (duration 5.8 s for 3+3 s of a 10 s clip, original unchanged); merge two clips adds durations; speed-up halves duration; crop to 202×360 (9:16) exact; caption, blur box, zoom export; GIF and still PNG; export under a size limit; timeline strip and waveform generated; undo/redo snapshots independent.
- **Rewind Peek logic:** planned start frames match the final file's start timestamp; grab-more; rapid repeated presses; very short buffer.
- **Hotkeys:** mapping, single-fire on hold, warn list, key name parsing.
- **Library:** scan, sidecar, filter/sort/favorites, thumbnail cache cap logic.
- **Packaged single-instance lock.**

### Packaged app under Wine (the real release `AdoClipper.exe`, 47,634,288 bytes, win-x64 self-contained, Avalonia)
Run with the fake capture (`ADOCLIPPER_FAKE=1`, a synthetic moving picture with running timestamp + tone) and Windows FFmpeg 9.1. Every screenshot in `screenshots/` is from this run and was looked at.
- Starts, splash → encoder check (software x264; says "no" for Quick Sync/NVENC/AMF and warns in yellow) → main window.
- **Wizard:** all 9 steps render (folder, key, length, limit, mic, encoder check, test clip, done). *(Wizard test-clip click itself was not exercised in the packaged run; it is covered by the engine tests.)*
- **Home:** both mode states, Ado mascot, "Ready · last N s in buffer" chip, recent clips, toasts.
- **Save flow with fake capture:** pressed "Save the last 30s" → buffer (330 s window) joined by stream copy → **saved clip, 30.00 s, 10,110,510 bytes, H.264 1280×720 + AAC, not re-encoded, limit 25 MB (25,000,000 bytes)**. File verified with ffprobe and shows the synthetic picture. Sidecar `.adoclip.json` written.
- **Error path seen for real:** during an earlier run FFmpeg could not open a work file in the .NET temp folder under Wine. The app did **not** lose footage: the toast said the clip could not be saved and that the footage is still in the buffer, and the log had the FFmpeg error. Root cause fixed (work folders now under app data) and the save then succeeded.
- **Library:** 8 clips listed (6 pre-made + 2 saved by the app), lazy thumbnails loaded for visible cards, duration/size/game/date shown, including files with no sidecar (probed once). `screenshots/clips.png`.
- **Editor:** opened a saved 30 s clip; proxy preview frame shown; timeline, In/Out, Cut-and-keep panel and bottom panels layout correct after the fix.
- **Settings, Performance, Help:** render correctly; no overlaps after fixes; Performance shows live values every second (1 FFmpeg process, buffer MB, encoder name, disk free).
- **Clips folder:** `Z:\tmp\ado-clips` (mapped temp folder) with the two app-saved clips and sidecars.
- **Rewind Peek:** under Wine the display-affinity exclusion call fails, so by design the card stays off and the fallback is used. With a QA-only override the window appeared but as a black box partly clipped — a Wine limitation (no compositor). **The look on Windows is not verified.**

### Workspace hygiene
- Tools, SDK, NuGet cache, FFmpeg builds, Wine prefix, test footage and work folders are all outside the project folder (`$HOME/ado-tools`, `/tmp`). No `bin/`, `obj/` or `publish/` inside the project. `du -sh` results are in `DELIVERY.md`.

## 2. Verified on real Windows
**None.** No Windows PC or Windows CI runner was available. Everything Windows-specific below is UNVERIFIED ON REAL WINDOWS.

## 3. Not verified
- Real capture on Windows: `gdigrab` full screen, region, window; behavior with exclusive fullscreen, HDR, multi-monitor, unplugged monitor, resolution change, sleep/resume, lock screen. Under Wine `gdigrab` failed with code 22 and the app retried and showed errors (retry loop observed in the log).
- Real audio: system sound (DirectShow loopback device), microphone input, audio device change, sync over long recordings.
- Hardware encoders: Intel Quick Sync on Arc A580 (the target), NVIDIA NVENC, AMD AMF.
- Global hotkeys while a game is focused; mouse side buttons; key still reaches the game; run-as-administrator behaviour.
- Rewind Peek on Windows: appearance, slide/fade, no focus, click-through, topmost, `WDA_EXCLUDEFROMCAPTURE` exclusion from clips, fallback when exclusion is missing, grab-more on the card.
- Save sound (not heard), Windows toast/Discord sharing, clipboard file copy, drag-out, Recycle Bin delete, Show in folder.
- Record Mode on Windows: countdown, pause/resume, bookmarks, disk-full stop, crash recovery on next launch, MP4 conversion, Split/Stop/Compress with real captures.
- Editor UI interactions (clicking In/Out, export buttons, undo/redo buttons) were not clicked under Wine — only opening a clip and seeing the layout. The same operations are covered by automated engine tests on Linux.
- Theme switch (Strawberry Milk) was not looked at in a screenshot. *(Light-theme colours are defined; contrast not visually checked.)*
- Window scaling 100–200 % and 1280×720 … 4K layouts (only 1600×900 at 100 % was seen).
- **Full size matrix** (1/30/60/120/300 s × 5/10/25/100 MB, high-motion + noise): written but not run.
- **Two-hour Record Mode soak** and multi-hour Clip Mode soak: not run.
- Library with 500 clips: not measured.

## RAM and CPU against the targets
No trustworthy measurement was possible without Windows. Under Wine the app's own Performance page showed a working set of about **912 MB** and private memory **0.0 MB** — Wine reports process memory differently and includes Wine's own overhead, so these are not Windows numbers. Linux `ps` shows 0 RSS for the Wine processes. **No target is claimed as met or missed; all five stay unverified until you run `REAL-PC-CHECKLIST.md` step 7.**

| Target | Design measure in the code | Measured |
|---|---|---|
| Idle / tray < 150 MB working set | Avalonia app, no tray loop, animations only while visible | Not measured on Windows. Wine figure (~912 MB) is not meaningful. |
| Clip buffer 5-min on disk adds < 100 MB | Segments written to disk; RAM mode off by default; RAM cap 512 MB default, max 2048 | Not measured. Performance page showed 0.0 MB private / .NET heap ≈ 6.4 MB and 33 MB buffer on disk under Wine. |
| Editor with 5-min clip < 450 MB | Only 3 proxy/frame images, one preview bitmap, no full decode; "Clear preview jobs" button | Not measured. |
| Library 500 clips < 300 MB | Lazy thumbnails for visible cards only, cache cap 200 MB, oldest removed | Not measured (8 items seen, lazy loading confirmed visually). |
| 2 h record growth < 50 MB | Nothing kept per frame in managed memory; segments on disk; JSON journal only | Not measured; soak not run. |

## Bugs found during testing (and fixed)
See `PROGRESS.md` → "Bugs found by testing and fixed" (13 items, including enum order, `-vsync` removal in FFmpeg 9, fast-cut `-to`, zoompan commas, temp-folder access under Wine, UI-thread probe deadlock, editor/settings/performance layout overlaps, tofu glyphs, blank wizard body, fake checkboxes removed).
