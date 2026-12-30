namespace AdoClipper.Core;

public enum CaptureState { Stopped, Buffering, PausedByDisk, PausedByBattery }

public sealed class PendingClip
{
    public int AnchorIndex { get; set; }
    public string Path { get; set; } = "";
    public double SavedDuration { get; set; }
    public double RequestedDuration { get; set; }
    public long LimitBytes { get; set; }
    public string Game { get; set; } = "";
    public bool Shortened { get; set; }
}

/// <summary>The brain that connects settings, capture, buffer, saving, recording, hotkeys and the disk guard.</summary>
public sealed class SessionController : IAsyncDisposable
{
    public AppPaths Paths { get; }
    public SettingsStore Store { get; }
    public AppSettings Settings { get; private set; }
    public EncoderDetection Encoder { get; private set; } = new(EncoderKind.Libx264, false, "Software H.264 (libx264)", Array.Empty<EncoderCheck>(), "Encoder check has not run yet.");
    public ClipSaveService Saver { get; } = new();
    public RewindPeekService Peek { get; } = new();
    public ThumbnailService Thumbs { get; }
    public HotkeyService Hotkeys { get; } = new();
    public RecordEngine Records { get; }
    public bool UseFakeCapture { get; set; }

    private SegmentBuffer? _buffer;
    private FfmpegCaptureSession? _clipCapture;
    private bool _clipStopping;
    private System.Threading.Timer? _guardTimer;
    private int _guardBusy;
    private AppMode _mode;
    public AppMode Mode => _mode;
    public CaptureState ClipState { get; private set; } = CaptureState.Stopped;
    public bool IsRecording { get; private set; }
    public bool IsRecordingPaused => Records.IsPaused;
    public string? ActiveGame { get; set; }
    public PendingClip? Pending { get; private set; }

    public event Action? StateChanged;
    public event Action<string>? Notice;
    public event Action<string>? PeekMessage; // text-only fallback when the card cannot show
    public event Action<SaveOutcome, PendingClip?>? ClipSaved;
    public event Action<PeekInfo, bool>? PeekReady;
    public event Action<RecordOutcome>? RecordSaved;
    public event Action<string>? Stage;

    public SessionController(AppPaths paths, SettingsStore store, AppSettings settings, bool? useFake = null)
    {
        Paths = paths;
        Store = store;
        Settings = settings;
        _mode = settings.ModeEnum;
        UseFakeCapture = useFake ?? (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("ADOCLIPPER_FAKE") == "1");
        Thumbs = new ThumbnailService(paths.ThumbsDir, (long)settings.Performance.ThumbnailCapMB * SizeMath.BytesPerMB);
        Records = new RecordEngine(paths);
        Records.Message += m => Notice?.Invoke(m);
    }

    public async Task InitializeAsync()
    {
        Settings = Settings.Normalize();
        Encoder = await EncoderDetector.DetectAsync(Settings.Encoder);
        Hotkeys.Configure(Settings.Hotkeys);
        Hotkeys.Warning += w => Notice?.Invoke(w);
        Hotkeys.Pressed += OnHotkey;
        Hotkeys.Start();
        _guardTimer = new System.Threading.Timer(_ => GuardTick(), null, 4000, 2000);
    }

    public void ApplySettings(AppSettings s)
    {
        Settings = s.Normalize();
        Store.Save(Settings);
        Hotkeys.Configure(Settings.Hotkeys);
        StateChanged?.Invoke();
    }

    private void OnHotkey(HotkeyAction a)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                switch (a)
                {
                    case HotkeyAction.SaveClip: await SaveClipAsync(Settings.Clip.SaveDurationSeconds); break;
                    case HotkeyAction.SaveClip2Min: await SaveClipAsync(120); break;
                    case HotkeyAction.SaveClip5Min: await SaveClipAsync(300); break;
                    case HotkeyAction.GrabMore: await GrabMoreAsync(); break;
                    case HotkeyAction.ToggleRecord: await ToggleRecordAsync(); break;
                    case HotkeyAction.Bookmark: Bookmark(); break;
                    case HotkeyAction.Screenshot: await ScreenshotAsync(); break;
                    case HotkeyAction.MuteMic: ToggleMic(); break;
                }
            }
            catch (Exception ex) { Log.Error($"Hotkey {a} failed", ex); }
        });
    }

    // ---------- Capture ----------

    public CaptureSpec BuildClipSpec(SegmentBuffer buffer)
    {
        var s = Settings;
        bool low = s.Performance.LowImpact;
        int fps = low ? Math.Min(20, s.Performance.ClipFps) : s.Performance.ClipFps;
        // Pick a capture bitrate that keeps the buffer light: 5 min at the clip limit would be the ceiling.
        long clipLimit = s.Clip.SizeLimitEnabled ? SizeMath.MbToBytes(s.Clip.SizeLimitMB) : 50 * SizeMath.BytesPerMB;
        double window = Math.Max(30, s.ClipWindowSeconds);
        var plan = SizeMath.Plan(Math.Max(clipLimit, 5 * SizeMath.BytesPerMB), window, s.Clip.Priority, 0, 0, 0);
        // Never encode the rolling buffer below a comfortable quality: buffer can be re-encoded on save.
        int kbps = Math.Clamp(plan.VideoKbps, 2500, 12000);
        var spec = NewCaptureSpec(fps, s.Clip.SegmentSeconds, kbps);
        spec.OutputPattern = buffer.NewRunPattern();
        return spec;
    }

    private CaptureSpec NewCaptureSpec(int fps, int segmentSeconds, int kbps)
    {
        var s = Settings;
        var spec = new CaptureSpec
        {
            Fps = fps, SegmentSeconds = segmentSeconds, VideoKbps = kbps, AudioKbps = 128, Threads = s.Performance.FfmpegThreads,
            Encoder = Encoder.Chosen, WithAudio = true, ShowCursor = s.Record.ShowCursor,
            FontFile = FindFont(), HighMotion = false,
        };
        if (UseFakeCapture)
        {
            spec.Kind = CaptureKind.Fake;
            spec.Width = 1280; spec.Height = 720;
            if (s.Performance.LowImpact) { spec.Width = 960; spec.Height = 540; }
        }
        else
        {
            var target = s.Record.CaptureTarget;
            if (target == "Region" && CaptureArgs.TryParseRegion(s.Record.Region, out var rx, out var ry, out var rw, out var rh))
            {
                spec.Kind = CaptureKind.Region; spec.Region = s.Record.Region; spec.Width = rw; spec.Height = rh;
            }
            else if (target == "Window" && !string.IsNullOrWhiteSpace(s.Record.WindowTitle))
            {
                spec.Kind = CaptureKind.Window; spec.WindowTitle = s.Record.WindowTitle;
            }
            else { spec.Kind = CaptureKind.Desktop; spec.Region = s.Record.Region; }
            spec.WithAudio = s.Record.RecordSystemAudio || s.Record.RecordMicrophone;
            spec.LoopbackDevice = s.Record.RecordSystemAudio ? s.Record.LoopbackDevice : "";
            spec.MicrophoneDevice = s.Record.RecordMicrophone ? s.Record.MicrophoneDevice : "";
        }
        return spec;
    }

    public static string? FindFont()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "assets", "fonts", "Quicksand-Bold.ttf"),
            Path.Combine(AppContext.BaseDirectory, "fonts", "Quicksand-Bold.ttf"),
            "/workspace/chats/084e4b786e19b89324f5658d/assets/fonts/Quicksand-Bold.ttf",
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<(bool Ok, string? Error)> StartClipBufferAsync()
    {
        if (ClipState == CaptureState.Buffering) return (true, null);
        if (!FfmpegLocator.Available)
        {
            var msg = "FFmpeg was not found. Put ffmpeg.exe and ffprobe.exe in the tools folder next to AdoClipper.exe, then press Retry.";
            Notice?.Invoke(msg);
            return (false, msg);
        }
        _buffer ??= SegmentBuffer.Create(Paths, Settings);
        _buffer.Start();
        var spec = BuildClipSpec(_buffer);
        var session = new FfmpegCaptureSession(spec);
        if (!session.Start(out var err))
        {
            ClipState = CaptureState.Stopped;
            await _buffer.StopAsync();
            StateChanged?.Invoke();
            return (false, err);
        }
        _clipCapture = session;
        _clipStopping = false;
        session.Exited += code => OnClipCaptureExited(session, code);
        ClipState = CaptureState.Buffering;
        Log.Info($"Clip buffer started ({spec.Kind}, {spec.Width}x{spec.Height}@{spec.Fps}, encoder {Encoder.Name}, window {_buffer.WindowSeconds}s).");
        StateChanged?.Invoke();
        return (true, null);
    }

    private int _restarting;
    private int _quickExits;
    private const int MaxQuickExits = 3; // stop the auto-restart loop when capture dies right after every start

    private static string Short(string s)
    {
        s = string.Join(" ", s.Split('\n', '\r', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()));
        return s.Length <= 180 ? s : s[..177] + "...";
    }

    private void OnClipCaptureExited(FfmpegCaptureSession dead, int exitCode)
    {
        if (_clipStopping) return;
        if (Interlocked.Exchange(ref _restarting, 1) == 1) return;
        if (ReferenceEquals(_clipCapture, dead)) _clipCapture = null;
        try { dead.Dispose(); } catch { }
        double uptime = (DateTime.UtcNow - dead.StartedUtc).TotalSeconds;
        var reason = dead.LastError;
        bool quick = uptime < 15;
        _quickExits = quick ? _quickExits + 1 : 0;
        Log.Warn($"Clip capture exited unexpectedly (code {exitCode} after {uptime:0.0} s, quick exit #{_quickExits})." +
                 (reason.Length > 0 ? $" FFmpeg said: {reason}" : " FFmpeg printed no error."));
        if (_quickExits > MaxQuickExits)
        {
            // It dies again and again right after it starts. Stop the loop and show the real reason.
            ClipState = CaptureState.Stopped;
            Interlocked.Exchange(ref _restarting, 0);
            Notice?.Invoke("Capture keeps stopping: " + (reason.Length > 0 ? Short(reason) : $"FFmpeg exits with code {exitCode} and no message.") + " Press Start to try again.");
            StateChanged?.Invoke();
            return;
        }
        Notice?.Invoke(reason.Length > 0
            ? $"The capture stopped ({Short(reason)}). AdoClipper is restarting it now."
            : "The capture stopped unexpectedly. AdoClipper is restarting it now.");
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200);
            if (_clipStopping || ClipState != CaptureState.Buffering || _buffer == null) return;
            for (int attempt = 1; attempt <= 3 && !_clipStopping; attempt++)
            {
                var spec = BuildClipSpec(_buffer);
                var s = new FfmpegCaptureSession(spec);
                if (s.Start(out _))
                {
                    _clipCapture = s;
                    Interlocked.Exchange(ref _restarting, 0);
                    s.Exited += code => OnClipCaptureExited(s, code);
                    Notice?.Invoke("Capture is running again.");
                    StateChanged?.Invoke();
                    return;
                }
                await Task.Delay(1500);
            }
            ClipState = CaptureState.Stopped;
            Interlocked.Exchange(ref _restarting, 0);
            Notice?.Invoke("Capture could not be restarted. Press Start to try again.");
            StateChanged?.Invoke();
        });
    }

    public async Task StopClipBufferAsync()
    {
        _clipStopping = true;
        var c = _clipCapture; _clipCapture = null;
        if (c != null)
        {
            await c.StopAsync();
            c.Dispose();
        }
        if (_buffer != null) await _buffer.StopAsync();
        ClipState = CaptureState.Stopped;
        StateChanged?.Invoke();
    }

    public async Task SetModeAsync(AppMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        Settings.ModeEnum = mode;
        Store.Save(Settings);
        if (mode == AppMode.Clip)
        {
            if (ClipState == CaptureState.Stopped && !IsRecording) await StartClipBufferAsync();
        }
        else
        {
            if (!IsRecording && ClipState == CaptureState.Buffering) await StopClipBufferAsync();
        }
        StateChanged?.Invoke();
    }

    public SegmentBuffer? Buffer => _buffer;
    public double BufferSeconds => _buffer?.AvailableSeconds ?? 0;
    public double BufferDiskMB => _buffer == null ? 0 : _buffer.TotalBytes / 1048576.0;

    // ---------- Clip saving ----------

    public SaveRequest BuildSaveRequest(double seconds, string? game = null, string? replaceGame = null)
    {
        var s = Settings;
        var g = !string.IsNullOrWhiteSpace(game) ? game! : (!string.IsNullOrWhiteSpace(ActiveGame) ? ActiveGame! : (string.IsNullOrWhiteSpace(s.ActiveGame) ? "Game" : s.ActiveGame));
        var profile = s.GameProfiles.FirstOrDefault(p => string.Equals(p.Game, g, StringComparison.OrdinalIgnoreCase));
        var limitMb = profile?.SizeLimitMB ?? s.Clip.SizeLimitMB;
        var priority = profile?.Priority ?? s.Clip.Priority;
        long limit = s.Clip.SizeLimitEnabled ? SizeMath.MbToBytes(limitMb) : 0;
        return new SaveRequest(seconds, limit, priority, s.EffectiveClipsFolder, g, s.FileNameTemplate, s.Subfolders,
            s.Clip.KeepFullQualityCopy, s.Performance.FfmpegThreads, Encoder.Chosen, 128);
    }

    public async Task<SaveOutcome?> SaveClipAsync(double seconds, string? game = null)
    {
        if (_buffer == null) return Fail("The clip buffer is not running. Start Clip Mode first.");
        if (_mode != AppMode.Clip && !IsRecording) { await StartClipBufferAsync(); }
        if (!await _buffer.WaitForFirstSegmentAsync(8000))
            return Fail("There is no footage yet. Give the capture a moment, then try again.");

        seconds = Math.Clamp(seconds, 1, 300);
        var req = BuildSaveRequest(seconds, game);
        SavePlanEvent? plan = null;
        void OnPlanned(SavePlanEvent p) { if (plan == null) plan = p; }
        Saver.SavePlanned += OnPlanned;
        // Peek immediately (independent of the save result): extract the first frames from the plan.
        var peekTask = Task.Run(async () =>
        {
            // Wait briefly for the plan callback (it fires before any encoding starts).
            for (int i = 0; i < 100 && plan == null; i++) await Task.Delay(10);
            if (plan == null) return;
            try
            {
                var work = Path.Combine(Paths.TempDir, "peek_" + Guid.NewGuid().ToString("N")[..8]);
                var info = await Peek.ExtractAsync(plan.Segments, plan.TrimFromStartSeconds, plan.DurationSeconds, work, false);
                CleanupOldPeekDirs();
                if (info.Frames.Count > 0) PeekReady?.Invoke(info, false);
                else PeekMessage?.Invoke($"Clip starts {Naming.FormatDuration(plan.DurationSeconds)} ago.");
            }
            catch (Exception ex) { Log.Warn($"Peek extraction failed: {ex.Message}"); }
        });
        try
        {
            var outcome = await Saver.SaveAsync(_buffer, req, null, null, new Progress<string>(m => Stage?.Invoke(m)));
            await peekTask;
            if (outcome.Success)
            {
                Pending = new PendingClip
                {
                    AnchorIndex = plan?.AnchorIndex ?? _buffer.NewestIndex, Path = outcome.FilePath!, SavedDuration = outcome.SavedDurationSeconds,
                    RequestedDuration = seconds, LimitBytes = req.LimitBytes, Game = req.Game, Shortened = outcome.ShortenedFromStart,
                };
                if (outcome.ShortenedFromStart && plan != null)
                {
                    // The start moved because of the size limit: show an updated peek with the real start frames.
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            double total = plan.Segments.Sum(x => x.DurationSeconds);
                            double newTrim = Math.Max(0, total - outcome.SavedDurationSeconds);
                            var work = Path.Combine(Paths.TempDir, "peek_" + Guid.NewGuid().ToString("N")[..8]);
                            var info = await Peek.ExtractAsync(plan.Segments, newTrim, outcome.SavedDurationSeconds, work, true);
                            if (info.Frames.Count > 0) PeekReady?.Invoke(info, true);
                        }
                        catch (Exception ex) { Log.Debug($"Updated peek: {ex.Message}"); }
                    });
                }
                CleanupStorageCap();
            }
            ClipSaved?.Invoke(outcome, Pending);
            return outcome;
        }
        finally { Saver.SavePlanned -= OnPlanned; }
    }

    private SaveOutcome Fail(string message)
    {
        var o = new SaveOutcome(false, null, null, "NotReady", message, 0, 0, false, false, false, 0);
        ClipSaved?.Invoke(o, null);
        return o;
    }

    /// <summary>Extend the clip back in time while the peek card is up. The clip still ends at the original press.</summary>
    public async Task<SaveOutcome?> GrabMoreAsync()
    {
        var p = Pending;
        if (p == null || _buffer == null)
        {
            Notice?.Invoke("Press your save key first. Then \"grab more\" can extend that clip further back.");
            return null;
        }
        double extra = Settings.Clip.GrabMoreSeconds;
        double newRequested = Math.Min(300, Math.Max(p.RequestedDuration, p.SavedDuration) + extra);
        if (newRequested <= Math.Max(p.RequestedDuration, p.SavedDuration) + 0.01)
        {
            Notice?.Invoke("This clip already covers the maximum 5 minutes.");
            return null;
        }
        var req = BuildSaveRequest(newRequested, p.Game);
        var maxTotal = Math.Min(300, Settings.Clip.MaxClipSeconds);
        if (newRequested > maxTotal) newRequested = maxTotal;
        req = req with { DurationSeconds = newRequested };
        Stage?.Invoke($"Grabbing {extra:0} more seconds…");
        var outcome = await Saver.SaveAsync(_buffer, req, p.AnchorIndex, p.Path, new Progress<string>(m => Stage?.Invoke(m)));
        if (outcome.Success)
        {
            Pending = new PendingClip
            {
                AnchorIndex = p.AnchorIndex, Path = outcome.FilePath ?? p.Path, SavedDuration = outcome.SavedDurationSeconds,
                RequestedDuration = newRequested, LimitBytes = req.LimitBytes, Game = p.Game, Shortened = outcome.ShortenedFromStart,
            };
            if (outcome.ShortenedFromStart) Notice?.Invoke("The size limit shortened the extended clip from the start.");
        }
        else Notice?.Invoke(outcome.Message + " Your earlier clip is unchanged.");
        ClipSaved?.Invoke(outcome, Pending);
        return outcome;
    }

    private void CleanupOldPeekDirs()
    {
        try
        {
            foreach (var d in Directory.GetDirectories(Paths.TempDir, "peek_*").OrderByDescending(Directory.GetCreationTimeUtc).Skip(2))
            {
                try { Directory.Delete(d, true); } catch { }
            }
        }
        catch { }
    }

    private void CleanupStorageCap()
    {
        var s = Settings;
        if (!s.AutoDeleteOldClips || s.StorageCapGB <= 0) return;
        try
        {
            long cap = (long)(s.StorageCapGB * 1_000_000_000);
            var items = LibraryService.Scan(new[] { s.EffectiveClipsFolder }).Where(i => !i.Favorite && !i.LimitExempt).OrderBy(i => i.ModifiedUtc).ToList();
            long total = items.Sum(i => i.SizeBytes);
            foreach (var it in items)
            {
                if (total <= cap) break;
                // Only ever delete files AdoClipper created (it writes a sidecar for each).
                if (ClipMeta.Read(it.Path) == null) continue;
                SafeDelete.File(it.Path, s.RecycleDeletedFiles);
                var side = ClipMeta.SidecarPath(it.Path);
                if (File.Exists(side)) SafeDelete.File(side, s.RecycleDeletedFiles);
                total -= it.SizeBytes;
                Log.Info($"Storage cap: removed old clip {it.FileName}");
            }
        }
        catch (Exception ex) { Log.Warn($"Storage cap cleanup: {ex.Message}"); }
    }

    // ---------- Recording ----------

    public RecordOptions BuildRecordOptions()
    {
        var s = Settings;
        var fps = s.Performance.LowImpact ? Math.Min(24, s.Record.Fps) : s.Record.Fps;
        var spec = NewCaptureSpec(fps, s.Clip.SegmentSeconds, 0);
        // Recording uses full quality unless a size limit with Compress is on.
        spec.VideoKbps = 0; // unlimited: set by encoder CRF instead
        return new RecordOptions
        {
            OutputFolder = s.EffectiveRecordingsFolder, Game = string.IsNullOrWhiteSpace(ActiveGame) ? (string.IsNullOrWhiteSpace(s.ActiveGame) ? "Recording" : s.ActiveGame) : ActiveGame!,
            FileNameTemplate = s.FileNameTemplate, Subfolders = s.Subfolders,
            LimitBytes = s.Record.SizeLimitEnabled ? SizeMath.MbToBytes(s.Record.SizeLimitMB) : 0,
            Strategy = s.Record.LimitStrategy, Priority = s.Clip.Priority, SaveAsMp4 = true,
            SegmentSeconds = Math.Max(2, s.Clip.SegmentSeconds), Threads = s.Performance.FfmpegThreads, Encoder = Encoder.Chosen, Fps = fps, SpecTemplate = spec,
        };
    }

    public async Task<bool> StartRecordingAsync()
    {
        if (IsRecording) return true;
        if (Settings.Record.BothMode && ClipState != CaptureState.Buffering)
        {
            // Keep the clip buffer alive during recording.
            var prevMode = _mode; _mode = AppMode.Clip;
            await StartClipBufferAsync();
            _mode = prevMode;
        }
        var opts = BuildRecordOptions();
        var res = await Records.StartAsync(opts);
        if (!res.Started)
        {
            Notice?.Invoke("Recording could not start: " + res.Error);
            return false;
        }
        IsRecording = true;
        StateChanged?.Invoke();
        Notice?.Invoke("Recording started.");
        return true;
    }

    public async Task<bool> ToggleRecordAsync()
    {
        if (!IsRecording) return await StartRecordingAsync();
        await StopRecordingAsync();
        return false;
    }

    public async Task StopRecordingAsync()
    {
        if (!IsRecording) return;
        Stage?.Invoke("Finishing the recording…");
        var outcome = await Records.StopAndFinalizeAsync(new Progress<string>(m => Stage?.Invoke(m)));
        IsRecording = false;
        StateChanged?.Invoke();
        RecordSaved?.Invoke(outcome);
        Notice?.Invoke(outcome.Message);
    }

    public async Task PauseRecordingAsync()
    {
        if (!IsRecording || IsRecordingPaused) return;
        await Records.PauseAsync();
        StateChanged?.Invoke();
        Notice?.Invoke("Recording paused.");
    }

    public async Task ResumeRecordingAsync()
    {
        if (!IsRecording || !IsRecordingPaused) return;
        await Records.ResumeAsync();
        StateChanged?.Invoke();
        Notice?.Invoke("Recording resumed.");
    }

    public void Bookmark()
    {
        if (!IsRecording) { Notice?.Invoke("Bookmarks only work while recording."); return; }
        Records.AddBookmark();
        Notice?.Invoke("Bookmark added.");
    }

    public void ToggleMic()
    {
        Settings.Record.RecordMicrophone = !Settings.Record.RecordMicrophone;
        Store.Save(Settings);
        Notice?.Invoke(Settings.Record.RecordMicrophone ? "Microphone is on for the next recording." : "Microphone is off.");
        StateChanged?.Invoke();
    }

    public async Task<SaveOutcome?> ScreenshotAsync()
    {
        if (_buffer == null || _buffer.Count == 0) { Notice?.Invoke("No frame to save yet. Start Clip Mode first."); return null; }
        var seg = _buffer.Snapshot()[^1];
        var (folder, _) = Naming.ResolveFolder(Settings.EffectiveClipsFolder, Settings.Subfolders, "Game", DateTime.Now);
        var path = Naming.UniquePath(folder, Naming.BuildFileName(Settings.FileNameTemplate, string.IsNullOrWhiteSpace(ActiveGame) ? "Game" : ActiveGame, DateTime.Now, 0, ".png").Replace("_0s.png", "_screenshot.png").Replace("_0s", "_screenshot"));
        var r = await new EditorService().ExportStillAsync(new EditorState(), Array.Empty<MediaInfo>(), seg.Path, Math.Max(0, seg.DurationSeconds - 0.2), path);
        var o = new SaveOutcome(r.Success, r.Path, null, r.Success ? null : "Failed", r.Success ? "Screenshot saved." : r.Message, 0, Ffmpeg.FileSize(path), false, false, false, 0);
        Notice?.Invoke(o.Message);
        return o;
    }

    // ---------- Disk guard ----------

    private async void GuardTick()
    {
        if (Interlocked.Exchange(ref _guardBusy, 1) == 1) return;
        try
        {
            double min = Settings.Performance.MinFreeDiskGB;
            double freeBuffer = DiskGuard.FreeGb(Paths.BufferDir);
            double freeClips = DiskGuard.FreeGb(Settings.EffectiveClipsFolder);
            double free = Math.Min(freeBuffer, freeClips);
            if (free <= 0) return;

            if (free < min)
            {
                if (ClipState == CaptureState.Buffering)
                {
                    Log.Warn($"Low disk space ({free:0.0} GB free). Pausing the clip buffer.");
                    await PauseClipForDiskAsync();
                }
                if (IsRecording && !IsRecordingPaused)
                {
                    await Records.PauseAsync();
                    StateChanged?.Invoke();
                    Notice?.Invoke($"Disk space is low ({free:0.0} GB free). Recording is paused to keep your disk safe. Free some space and press Resume.");
                }
                if (IsRecording && IsRecordingPaused && Records.ElapsedSeconds >= 0)
                {
                    if (Records.CurrentBytes() >= Records.Journal?.Options.LimitBytes && Records.Journal?.Options.LimitBytes > 0 && Records.Journal.Options.Strategy == RecordLimitStrategy.Stop)
                    {
                        await StopRecordingAsync();
                    }
                }
                return;
            }
            if (free >= min + 0.2)
            {
                if (ClipState == CaptureState.PausedByDisk && _mode == AppMode.Clip && !IsRecording)
                {
                    Log.Info("Disk space is back. Resuming the clip buffer.");
                    await StartClipBufferAsync();
                    Notice?.Invoke("Disk space is back. Clip Mode is ready again.");
                }
                if (IsRecording && IsRecordingPaused && ClipState != CaptureState.PausedByDisk)
                {
                    // Only auto-resume the recording if it was paused by low disk (not by the user).
                }
            }
            if (IsRecording && !IsRecordingPaused && Records.Journal?.Options.LimitBytes > 0 && Records.Journal.Options.Strategy == RecordLimitStrategy.Stop)
            {
                if (Records.CurrentBytes() >= Records.Journal.Options.LimitBytes)
                {
                    Notice?.Invoke($"The recording reached the size limit of {SizeMath.BytesToMb(Records.Journal.Options.LimitBytes):0.#} MB and was stopped safely.");
                    await StopRecordingAsync();
                }
            }
            if (Settings.Performance.LowImpact && ClipState == CaptureState.Buffering && _mode == AppMode.Clip && Buffer is { } b && b.Count > 0)
            {
                if (b.TotalBytes > (long)(Settings.Clip.RamBufferCapMB * SizeMath.BytesPerMB))
                {
                    // hard cap safety for RAM mode; disk mode prunes by window in SegmentBuffer
                }
            }
        }
        catch (Exception ex) { Log.Error("Disk guard failed", ex); }
        finally { Interlocked.Exchange(ref _guardBusy, 0); }
    }

    private async Task PauseClipForDiskAsync()
    {
        _clipStopping = true;
        var c = _clipCapture; _clipCapture = null;
        if (c != null) { await c.StopAsync(); c.Dispose(); }
        if (_buffer != null) await _buffer.StopAsync();
        ClipState = CaptureState.PausedByDisk;
        StateChanged?.Invoke();
        Notice?.Invoke("Disk space is low, so Clip Mode is paused. Free some space and it starts again by itself.");
    }

    // ---------- Recovery ----------

    public List<SessionJournal> FindRecoverable() => RecordEngine.FindRecoverable(Paths);

    public async Task<RecordOutcome> RecoverAsync(SessionJournal j)
    {
        var o = await RecordEngine.RecoverAsync(Paths, j);
        RecordSaved?.Invoke(o);
        return o;
    }

    public async ValueTask DisposeAsync()
    {
        try { _guardTimer?.Dispose(); } catch { }
        Hotkeys.Dispose();
        await StopClipBufferAsync();
        await Records.DisposeAsync();
    }
}
