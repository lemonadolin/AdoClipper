# AdoClipper — checklist for your real Windows PC

Do these in order. Each step says what you should see. Takes about 15 minutes.

## 0. Prepare
1. Put `AdoClipper.exe` in its own folder, for example `C:\AdoClipper\`.
2. Download Windows FFmpeg (gyan.dev "release essentials" build is fine) and copy `ffmpeg.exe` and `ffprobe.exe` to `C:\AdoClipper\tools\ffmpeg\`.
3. Start `AdoClipper.exe`. Windows SmartScreen may warn because the exe is not signed — choose "More info" → "Run anyway".

## 1. First run
- The welcome wizard appears. Click through all 9 steps.
- On "Encoder check": **Intel Quick Sync (H.264)** should say OK on your Arc A580. If only "Software H.264" says OK, note it — the app will also warn you in yellow.
- On "Make a test clip": a clip should appear in your chosen folder and in the library.
- The **Rewind Peek** card should slide into the top-right corner for about 3 seconds, show 3 small frames, then fade. It must not take focus or clicks. Check that it does **not** appear in the saved clip when you play it.

## 2. Clip Mode (pink)
1. Home should say "Ready! Press F8 to save the last 30s." with a green "Ready · last N s in buffer" chip.
2. Start a game (windowed or borderless; exclusive fullscreen may block capture — the app will tell you).
3. Press **F8** in game. Expect: toast + sound in the app, Rewind Peek card, a new clip in your folder.
4. Press **F8** twice quickly. Both clips must be saved with different names.
5. Press **F10** (2 min) and **F11** (5 min) after playing a few minutes.
6. While the card is up, press **F9**: the clip should get 30 s longer at the start and the card should update.
7. Right-click the new clip → Properties → **Size must not be over 25 MB**. Check the duration matches.
8. Play the clip: picture and game sound must be in sync. If there is no sound, open Settings → Advanced → check the system sound device name and run Self-test.

## 3. Record Mode (cyan)
1. Switch the toggle at the top of Home to Record Mode. Press **F7**. Expect a countdown if you set one, and a live timer and file size.
2. Press **F6** once (bookmark). Press **F7** again to stop.
3. The file appears in Clips with a "Recording" chip. Play it.
4. Optional: turn "Limit recording size" on, choose Split, limit 10 MB, record long enough to pass 10 MB. Each part must be under 10 MB and play without gaps.
5. Kill the app (Task Manager) during a recording, then start it again. It should offer to recover the recording.

## 4. Hotkeys with a game focused
- In Settings → Hotkeys, rebind the save key by clicking its box and pressing a key (try numpad 5 or a mouse side button).
- Start your game, press the key. It must save. If nothing happens, the game runs as administrator: start AdoClipper with "Run as administrator" too.

## 5. Size limit
- Settings → Clip Mode: set size limit to 10 MB, length 1 min. Save a clip while playing something busy.
- The toast tells you the quality (for example "480p30, Okay"). Check Explorer: the file must be ≤ 10 MB (10,000,000 bytes) and must play.

## 6. Editor
1. Clips → "Open in editor" on a clip.
2. Drag the seek bar, press Play/Pause, Step back/fwd. (Preview has no sound — by design.)
3. Set In and Out (I / O keys or the buttons), choose **Precise**, press "Export video". A new file appears; the original is unchanged.
4. Try "Cut out selection", "Split at playhead", a 9:16 crop, a caption, a GIF export and "Save frame as PNG".

## 7. Performance and load (your Arc A580)
1. Open a game with a frame-rate counter.
2. Note FPS in game for 1 minute with AdoClipper closed.
3. Open AdoClipper (Clip Mode ready), play 1 minute, write down FPS.
4. Open Task Manager → Details → `AdoClipper.exe` and `ffmpeg.exe`: working set. Copy the numbers from the Performance page too.
5. Open the Editor with a 5-minute clip and write the memory.
6. After about 15 minutes of recording, compare memory with the start.
7. Send the numbers back if you can — they are exactly what is missing from `TEST_REPORT.md`.
8. Press "Export diagnostics" on the Performance page and send the zip too.

## Known limits
- Exclusive fullscreen and HDR games may record black or washed out; use borderless fullscreen.
- The Rewind Peek card can never show over exclusive fullscreen; the sound and toast still tell you the clip is saved.
- FFmpeg and hardware encoders are only as good as your installed GPU driver: update the Intel Arc driver first.
