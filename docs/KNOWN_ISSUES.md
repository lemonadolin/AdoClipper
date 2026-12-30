# AdoClipper — known issues and limits

Written honestly. If something is here, it was not proven in this build.

## Not verified on real Windows (test on your PC first)
1. **Real screen capture** (`gdigrab`: full screen, region, one window). Under Wine `gdigrab` exits with code 22; only the synthetic test capture ran.
2. **Real audio** (system sound via `dshow` loopback, microphone). There is no true WASAPI loopback in this build: system sound relies on a DirectShow loopback device such as "virtual-audio-capturer", which you may have to install and type into Settings. Verify with the Self-test button.
3. **Intel Quick Sync / NVENC / AMF**. The app runs a real test encode at startup and only uses an encoder that passes. On the test machine (Wine) only software x264 worked, and the app says so in yellow on the Performance page. Quick Sync on an Intel Arc A580 is untested.
4. **Global hotkeys while a game is focused** (F6–F11, numpad, mouse side buttons). The key polling is Windows-only code and never ran on Windows here.
5. **Rewind Peek on Windows**: the card layout, the `WDA_EXCLUDEFROMCAPTURE` exclusion, click-through and no-activate behaviour. Under Wine the exclusion call fails, so the card stays off (as designed). A QA-only environment variable `ADOCLIPPER_PEEK_FORCE=1` was used once to look at the window under Wine: it appeared as a black opaque box with the card partly clipped (Wine has no compositor). **Do not judge the look from Wine.**
6. **Recycle Bin delete**, **drag a clip into another app**, **Copy file** (clipboard file list) — Windows-only paths, not tested.
7. **Save sound** and the WAV playback were not heard in the sandbox.
8. **Two-hour recording soak** and **multi-hour Clip Mode soak** were NOT run. Only short runs (tens of seconds) happened.
9. **Memory targets** (<150 MB idle, +<100 MB clip buffer, <450 MB editor with 5-min clip, <300 MB library with 500 clips, <50 MB growth over 2 h) were **not measured on Windows**. Under Wine the Performance page showed ~912 MB "working set" and 0.0 MB "private memory": Wine reports memory differently, so those numbers mean nothing for Windows. The Performance page therefore shows a yellow "using more memory" advice under Wine. No RAM or CPU target is claimed as met.
10. **Full size matrix** (durations 1/30/60/120/300 s × limits 5/10/25/100 MB) is written as a gated test (`ADO_FULL_MATRIX=1`) and was **not run**. Smaller size-limit tests (0.7 MB, 0.06 MB, 25 MB) did run and passed.

## Behaviour you should know
- **Clip Mode starts capturing as soon as the app opens** (that is what makes F8 instant). If capture fails (for example exclusive-fullscreen game), AdoClipper retries with a short pause and keeps the last error in the toast and log. It does not silently give up; it also does not stop trying while the app is running.
- **Rewind Peek needs `WDA_EXCLUDEFROMCAPTURE`** (Windows 10 2004+). If the call fails, the card stays hidden and you get the toast + sound instead. On Windows it is always excluded from captures; it is never shown while excluded.
- **Editor preview has no sound** and shows small proxy frames only. Sound and captions appear in the exported file.
- **Fast export** copies without re-encoding and snaps cuts to keyframes (up to about 1 s with AdoClipper clips). Use Precise for exact frames.
- **GIF export** is capped in length and resolution in the engine (short, small).
- **Library thumbnails** are generated only for cards on screen; clips without a sidecar (moved in from outside) are probed once with ffprobe, so a very large folder of foreign videos may take a moment on first open.
- **HDR**: no tone-mapping. HDR game video will look washed out or dark in clips.
- **Per-app audio**, webcam corner, click highlights, tray icon, start with Windows, pause on battery, controller hotkeys, weekly highlights and auto high-plays are **not built**. Nothing in the UI pretends they exist.
- **Blocking a hotkey from reaching the game** is not offered (polling cannot block keys).
- **Clip capture can stop by itself on real Windows** (for example in an exclusive-fullscreen game or when the screen resolution or the secured desktop changes). The app restarts capture automatically. If it stops again within 15 s of every start, the app now stops the loop, shows the FFmpeg error line in the toast, and writes it to `%APPDATA%\AdoClipper\logs\adoclipper.log`. Press Start to try again after you close the game or change the capture target (Settings → Capture → One window / Region).
- **FFmpeg 9.1 is bundled in the release ZIP** (`ffmpeg\` folder next to `AdoClipper.exe`), but not in the git repository. If you build from source, put the free gyan.dev "release essentials" `ffmpeg.exe` and `ffprobe.exe` in an `ffmpeg` or `tools\ffmpeg` folder next to the exe, or set `ADOCLIPPER_FFMPEG_DIR`. Without FFmpeg the app still opens and explains what is missing; capture and saving need it.
- **Close button quits the app** (no tray).

## Known small flaws
- In the editor, the first preview frame can take a second or two to appear on a slow machine.
- In the library, card buttons wrap onto several lines in a narrow window; readable, not elegant.
- Toasts that are longer than the toast width are shortened with an ellipsis.
- Under Wine only, the splash screen stays a few seconds longer than the encoder check because of slow software rendering.
