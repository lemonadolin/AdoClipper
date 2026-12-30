using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AdoClipper.Core;

public sealed class RecordOptions
{
    public string OutputFolder { get; set; } = "";
    public string Game { get; set; } = "";
    public string FileNameTemplate { get; set; } = "{game}_{date}_{time}_{duration}";
    public SubfolderMode Subfolders { get; set; } = SubfolderMode.None;
    public long LimitBytes { get; set; } // 0 = off
    public RecordLimitStrategy Strategy { get; set; } = RecordLimitStrategy.Split;
    public QualityPriority Priority { get; set; } = QualityPriority.Balanced;
    public bool SaveAsMp4 { get; set; } = true;
    public int SegmentSeconds { get; set; } = 2;
    public int Threads { get; set; } = 2;
    public EncoderKind Encoder { get; set; } = EncoderKind.Libx264;
    public int Fps { get; set; } = 30;
    public CaptureSpec SpecTemplate { get; set; } = new();
}

public sealed class SessionJournal
{
    public string Id { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    public string State { get; set; } = "recording"; // recording | stopped | recovered
    public RecordOptions Options { get; set; } = new();
    public List<string> Runs { get; set; } = new();
    public List<double> Bookmarks { get; set; } = new();
    public double PausedSeconds { get; set; }
}

public sealed record RecordStartResult(bool Started, string? SessionId, string? Error);

public sealed record RecordOutcome(bool Success, IReadOnlyList<string> Files, string Message, string? Error, double DurationSeconds, bool Split, bool Compressed, bool Recovered);

public sealed class RecordEngine : IAsyncDisposable
{
    private readonly AppPaths _paths;
    private readonly object _gate = new();
    private SessionJournal? _journal;
    private FfmpegCaptureSession? _capture;
    private DateTime? _pausedAt;
    private readonly List<double> _activePauseSpans = new(); // pairs of pause-start / resume times in seconds since start
    private double _pausedAccum;
    public SessionJournal? Journal { get { lock (_gate) return _journal; } }
    public bool IsRecording => _capture is { Running: true };
    public bool IsPaused { get; private set; }
    public DateTime? StartedUtc => _journal?.StartedUtc;
    public event Action<string>? Message;

    public RecordEngine(AppPaths paths) => _paths = paths;

    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static string SessionDir(AppPaths paths, string id) => Path.Combine(paths.SessionsDir, id);
    public static string JournalPath(string sessionDir) => Path.Combine(sessionDir, "session.json");

    /// <summary>Wall-clock time since Start, not counting paused time.</summary>
    public double ElapsedSeconds
    {
        get
        {
            var j = _journal;
            if (j == null) return 0;
            var end = IsPaused && _pausedAt != null ? _pausedAt.Value : DateTime.UtcNow;
            double total = (end - j.StartedUtc).TotalSeconds - _pausedAccum;
            return Math.Max(0, total);
        }
    }

    public long CurrentBytes()
    {
        var j = _journal;
        if (j == null) return 0;
        long sum = 0;
        foreach (var run in j.Runs)
        {
            var dir = Path.Combine(SessionDir(_paths, j.Id), run);
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "seg_*.mkv"))
            {
                try { sum += new FileInfo(f).Length; } catch { }
            }
        }
        return sum;
    }

    public async Task<RecordStartResult> StartAsync(RecordOptions options, string? resumeSessionId = null)
    {
        string id = resumeSessionId ?? DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var sessionDir = SessionDir(_paths, id);
        Directory.CreateDirectory(sessionDir);
        _journal = new SessionJournal { Id = id, StartedUtc = DateTime.UtcNow, State = "recording", Options = options, Runs = new List<string>() };
        SaveJournal();
        var err = await StartRunAsync();
        if (err != null) return new RecordStartResult(false, id, err);
        return new RecordStartResult(true, id, null);
    }

    private async Task<string?> StartRunAsync()
    {
        var j = _journal!;
        var runName = $"run_{j.Runs.Count + 1:000}";
        var runDir = Path.Combine(SessionDir(_paths, j.Id), runName);
        Directory.CreateDirectory(runDir);
        j.Runs.Add(runName);
        SaveJournal();

        var spec = CloneSpec(j.Options.SpecTemplate);
        spec.OutputPattern = Path.Combine(runDir, "seg_%06d.mkv");
        spec.SegmentSeconds = j.Options.SegmentSeconds;
        spec.Encoder = j.Options.Encoder;
        spec.Fps = j.Options.Fps;
        spec.Threads = j.Options.Threads;
        var session = new FfmpegCaptureSession(spec);
        if (!session.Start(out var err)) return err;
        _capture = session;
        IsPaused = false;
        Log.Info($"Recording run {runName} started in {runDir}");
        return null;
    }

    public async Task PauseAsync()
    {
        if (!IsRecording || IsPaused) return;
        IsPaused = true;
        _pausedAt = DateTime.UtcNow;
        var c = _capture; _capture = null;
        if (c != null) await c.StopAsync();
        SaveJournal();
        Log.Info("Recording paused.");
    }

    public async Task ResumeAsync()
    {
        if (!IsPaused) return;
        if (_pausedAt != null) _pausedAccum += (DateTime.UtcNow - _pausedAt.Value).TotalSeconds;
        _pausedAt = null;
        IsPaused = false;
        var err = await StartRunAsync();
        if (err != null) Message?.Invoke("Could not resume recording: " + err);
        SaveJournal();
        Log.Info("Recording resumed.");
    }

    /// <summary>Stop capture and return the list of segment files in order.</summary>
    public async Task<(SessionJournal? Journal, List<string> Segments)> StopCaptureAsync()
    {
        var c = _capture; _capture = null;
        if (c != null) await c.StopAsync();
        IsPaused = false;
        var j = _journal;
        if (j == null) return (null, new List<string>());
        if (_pausedAt != null) { _pausedAccum += (DateTime.UtcNow - _pausedAt.Value).TotalSeconds; _pausedAt = null; }
        j.PausedSeconds = _pausedAccum;
        j.EndUtc = DateTime.UtcNow;
        var segments = CollectSegments(j, SessionDir(_paths, j.Id));
        return (j, segments);
    }

    public static List<string> CollectSegments(SessionJournal j, string? sessionDir = null)
    {
        var list = new List<string>();
        var baseDir = sessionDir!;
        foreach (var run in j.Runs)
        {
            var dir = Path.Combine(baseDir, run);
            if (!Directory.Exists(dir)) continue;
            var files = Directory.GetFiles(dir, "seg_*.mkv").OrderBy(f => f).ToList();
            // The last file of a run that ended uncleanly (crash) may be incomplete. Keep it only if ffprobe accepts it later.
            list.AddRange(files);
        }
        return list;
    }

    public void SaveJournal()
    {
        var j = _journal;
        if (j == null) return;
        try
        {
            var dir = SessionDir(_paths, j.Id);
            Directory.CreateDirectory(dir);
            var tmp = JournalPath(dir) + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(j, JsonOptions));
            File.Move(tmp, JournalPath(dir), true);
        }
        catch (Exception ex) { Log.Warn($"Could not write the session journal: {ex.Message}"); }
    }

    public void AddBookmark()
    {
        var j = _journal;
        if (j == null) return;
        j.Bookmarks.Add(Math.Round(ElapsedSeconds, 2));
        SaveJournal();
    }

    /// <summary>Stop, then build the final file(s) according to the size strategy.</summary>
    public async Task<RecordOutcome> StopAndFinalizeAsync(IProgress<string>? progress = null)
    {
        var (j, segments) = await StopCaptureAsync();
        if (j == null) return new RecordOutcome(false, Array.Empty<string>(), "Nothing is being recorded.", "NoSession", 0, false, false, false);
        SaveJournal();
        var outcome = await FinalizeAsync(j, segments, SessionDir(_paths, j.Id), progress);
        j.State = "stopped";
        SaveJournal();
        _journal = null;
        return outcome;
    }

    /// <summary>Turn the segments of a session into final files. Also used for crash recovery.</summary>
    public static async Task<RecordOutcome> FinalizeAsync(SessionJournal j, List<string> segments, string sessionDir, IProgress<string>? progress = null)
    {
        void Stage(string s) => progress?.Report(s);
        var work = WorkDirs.Create("adorec_");
        Directory.CreateDirectory(work);
        try
        {
            // Drop unreadable tail segments (typical after a crash).
            var good = new List<(string Path, double Dur, long Size)>();
            foreach (var s in segments)
            {
                if (!File.Exists(s)) continue;
                var info = await Ffprobe.ProbeAsync(s);
                if (info == null || info.DurationSeconds <= 0.05 || !info.HasVideo) { Log.Warn($"Skipping unreadable segment {Path.GetFileName(s)}"); continue; }
                good.Add((s, info.DurationSeconds, info.SizeBytes));
            }
            if (good.Count == 0)
                return new RecordOutcome(false, Array.Empty<string>(), "The recording contained no readable footage.", "Empty", 0, false, false, false);
            double total = good.Sum(g => g.Dur);

            Stage("Joining the recording…");
            var listPath = WriteList(work, good.Select(g => g.Path).ToList(), 0);
            var joined = Path.Combine(work, "joined.mkv");
            var r = await Ffmpeg.RunEnsuringDirAsync(new[]
            {
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "concat", "-safe", "0", "-i", listPath,
                "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy", "-f", "matroska", joined
            }, 300_000);
            if (r.Ok == false || Ffmpeg.FileSize(joined) == 0)
                return new RecordOutcome(false, Array.Empty<string>(), "The recording could not be joined: " + r.LastErrorLines, "JoinFailed", total, false, false, false);

            long joinedSize = Ffmpeg.FileSize(joined);
            long limit = j.Options.LimitBytes;
            var (folder, folderWarning) = Naming.ResolveFolder(j.Options.OutputFolder, j.Options.Subfolders, j.Options.Game, DateTime.Now);
            var stamp = j.StartedUtc.ToLocalTime();
            string baseName = Path.GetFileNameWithoutExtension(Naming.BuildFileName(j.Options.FileNameTemplate, string.IsNullOrWhiteSpace(j.Options.Game) ? "Recording" : j.Options.Game, stamp, total, ".mp4"));
            string ext = j.Options.SaveAsMp4 ? ".mp4" : ".mkv";
            var outputs = new List<string>();
            bool split = false, compressed = false;

            if (limit <= 0 || joinedSize <= limit)
            {
                var outPath = Naming.UniquePath(folder, baseName + ext);
                await PlaceAsync(joined, outPath, ext, work);
                outputs.Add(outPath);
                ClipMeta.Write(outPath, MakeMeta(j, total, "Full quality", false, 0));
            }
            else if (j.Options.Strategy == RecordLimitStrategy.Compress)
            {
                Stage("Compressing the recording to fit the size limit…");
                var comp = await CompressToFitAsync(joined, total, limit, j.Options, work, progress);
                if (comp != null && Ffmpeg.FileSize(comp) > 0 && Ffmpeg.FileSize(comp) <= limit)
                {
                    var outPath = Naming.UniquePath(folder, baseName + "_compressed" + ext);
                    await PlaceAsync(comp!, outPath, ext, work);
                    outputs.Add(outPath);
                    compressed = true;
                    var meta = MakeMeta(j, total, "Compressed to fit", false, SizeMath.BytesToMb(limit));
                    meta.ReEncoded = true;
                    ClipMeta.Write(outPath, meta);
                }
                else
                {
                    // Compress could not reach the limit: split instead so nothing is lost and the limit still holds.
                    Stage("Compression could not reach the limit. Splitting into parts instead…");
                    outputs.AddRange(await SplitAsync(joined, good, total, limit, folder, baseName, ext, j, work));
                    split = true;
                }
            }
            else // Split (and Stop, which normally stops recording before this point)
            {
                Stage("Splitting the recording into parts under the limit…");
                outputs.AddRange(await SplitAsync(joined, good, total, limit, folder, baseName, ext, j, work));
                split = true;
            }

            string msg = split
                ? $"Saved as {outputs.Count} parts, each under {SizeMath.BytesToMb(limit):0.#} MB."
                : compressed ? $"Saved and compressed to fit under {SizeMath.BytesToMb(limit):0.#} MB." : $"Saved your recording ({Naming.FormatDuration(total)}).";
            if (folderWarning != null) msg += " " + folderWarning;
            Log.Info($"Recording finalized: {string.Join("; ", outputs)} ({total:0.0}s)");
            return new RecordOutcome(true, outputs, msg, null, total, split, compressed, false);
        }
        catch (Exception ex)
        {
            Log.Error("Recording finalize failed", ex);
            return new RecordOutcome(false, Array.Empty<string>(), "The recording could not be finalized: " + ex.Message, "Failed", 0, false, false, false);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }
    }

    private static ClipMetadata MakeMeta(SessionJournal j, double total, string rating, bool recovered, double limitMb) => new()
    {
        Game = j.Options.Game, Kind = "recording", DurationSeconds = total, SavedUtc = DateTime.UtcNow,
        Rating = rating, SizeLimitMB = limitMb, LimitApplied = j.Options.LimitBytes > 0, RecoveredFromCrash = recovered ? j.Id : null,
    };

    private static async Task PlaceAsync(string joined, string outPath, string ext, string work)
    {
        if (ext == ".mp4")
        {
            var remux = Path.Combine(work, "remux.mp4");
            var r = await Ffmpeg.RunEnsuringDirAsync(new[]
            {
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", joined, "-map", "0:v:0?", "-map", "0:a:0?",
                "-c", "copy", "-movflags", "+faststart", remux
            }, 300_000);
            if (r.Ok && Ffmpeg.FileSize(remux) > 0) { File.Move(remux, outPath); return; }
            Log.Warn("MP4 remux failed; saving as MKV instead.");
            outPath = Path.ChangeExtension(outPath, ".mkv");
        }
        File.Copy(joined, outPath, false);
    }

    /// <summary>Split by whole segments so there is no re-encode and no gap between parts.</summary>
    private static async Task<List<string>> SplitAsync(string joined, List<(string Path, double Dur, long Size)> good, double total, long limit,
        string folder, string baseName, string ext, SessionJournal j, string work)
    {
        var outputs = new List<string>();
        // Group segments using n% spare room for container overhead.
        long budget = (long)(limit * 0.97);
        var groups = new List<List<(string Path, double Dur, long Size)>>();
        var current = new List<(string Path, double Dur, long Size)>();
        long curSize = 0;
        foreach (var g in good)
        {
            if (current.Count > 0 && curSize + g.Size > budget)
            {
                groups.Add(current); current = new List<(string, double, long)>(); curSize = 0;
            }
            current.Add(g); curSize += g.Size;
        }
        if (current.Count > 0) groups.Add(current);

        int part = 1;
        foreach (var grp in groups)
        {
            var partPath = Naming.UniquePath(folder, groups.Count > 1 ? $"{baseName}_part{part}{ext}" : baseName + ext);
            var list = WriteList(work, grp.Select(x => x.Path).ToList(), 0);
            var joinedPart = Path.Combine(work, $"part_{part}.mkv");
            await Ffmpeg.RunEnsuringDirAsync(new[]
            {
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "concat", "-safe", "0", "-i", list,
                "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy", "-f", "matroska", joinedPart
            }, 300_000);
            long size = Ffmpeg.FileSize(joinedPart);
            if (size > limit && grp.Count == 1)
            {
                // One single segment is bigger than the whole limit: re-encode this part down.
                var fixedPart = await CompressSingleAsync(joinedPart, grp[0].Dur, limit, j.Options, work, part);
                if (fixedPart != null) { joinedPart = fixedPart; size = Ffmpeg.FileSize(fixedPart); }
            }
            if (size > limit) Log.Warn($"Part {part} is {size} bytes, over the limit {limit}. This should not happen.");
            await PlaceAsync(joinedPart, partPath, ext, work);
            if (ext == ".mp4")
            {
                // PlaceAsync may have switched to .mkv if the remux failed.
                var mkv = Path.ChangeExtension(partPath, ".mkv");
                if (!File.Exists(partPath) && File.Exists(mkv)) partPath = mkv;
            }
            var meta = MakeMeta(j, grp.Sum(x => x.Dur), "Split part", false, SizeMath.BytesToMb(limit));
            meta.FullQualityCopy = null;
            ClipMeta.Write(partPath, meta);
            outputs.Add(partPath);
            part++;
        }
        return outputs;
    }

    private static async Task<string?> CompressSingleAsync(string input, double duration, long limit, RecordOptions options, string work, int tag)
    {
        var info = await Ffprobe.ProbeAsync(input);
        int w = info?.Width ?? 1280, h = info?.Height ?? 720, fps = info is { Fps: > 0 } ? (int)Math.Round(info.Fps) : 30;
        var plan = SizeMath.Plan(limit, Math.Max(1, duration), options.Priority, w, h, fps);
        foreach (var factor in new[] { 1.0, 0.8, 0.62, 0.45 })
        {
            var outPath = Path.Combine(work, $"fix_{tag}_{factor:0.00}.mp4");
            var res = await Ffmpeg.RunEnsuringDirAsync(EncodeArgs(input, outPath, plan.Width, plan.Height, plan.Fps, Math.Max(32, (int)(plan.VideoKbps * factor)), options.Threads, options.Encoder), 300_000);
            long sz = Ffmpeg.FileSize(outPath);
            if (res.Ok && sz > 0 && sz <= limit) return outPath;
        }
        return null;
    }

    private static async Task<string?> CompressToFitAsync(string input, double duration, long limit, RecordOptions options, string work, IProgress<string>? progress)
    {
        var info = await Ffprobe.ProbeAsync(input);
        int w = info?.Width ?? 1280, h = info?.Height ?? 720, fps = info is { Fps: > 0 } ? (int)Math.Round(info.Fps) : 30;
        double dur = info?.DurationSeconds is > 0 ? info!.DurationSeconds : duration;
        var plan = SizeMath.Plan(limit, Math.Max(1, dur), options.Priority, w, h, fps);
        // If compression is very heavy, shrink resolution one extra step to keep it watchable.
        if (plan.VideoKbps < 300 && plan.Width > 854) plan = plan with { Width = 854, Height = 480, Fps = Math.Min(plan.Fps, 30), Rating = SizeMath.RatingText(SizeMath.Rate(SizeMath.BitsPerPixelPerFrame(plan.VideoKbps, 854, 480, Math.Min(plan.Fps, 30)))) };
        if (plan.VideoKbps < 150 && plan.Width > 640) plan = plan with { Width = 640, Height = 360, Fps = Math.Min(plan.Fps, 30), Rating = SizeMath.RatingText(SizeMath.Rate(SizeMath.BitsPerPixelPerFrame(plan.VideoKbps, 640, 360, Math.Min(plan.Fps, 30)))) };
        var factors = new[] { 1.0, 0.82, 0.66, 0.5, 0.38 };
        string? best = null;
        foreach (var f in factors)
        {
            progress?.Report($"Compressing ({plan.Height}p{plan.Fps}, {plan.Rating})…");
            var outPath = Path.Combine(work, $"comp_{f:0.00}.mp4");
            var res = await Ffmpeg.RunEnsuringDirAsync(EncodeArgs(input, outPath, plan.Width, plan.Height, plan.Fps, Math.Max(32, (int)(plan.VideoKbps * f)), options.Threads, options.Encoder), 900_000);
            long sz = Ffmpeg.FileSize(outPath);
            if (res.Ok && sz > 0 && sz <= limit) return outPath;
            if (sz > 0) best = outPath;
        }
        return null; // caller falls back to splitting
    }

    public static List<string> EncodeArgs(string input, string outPath, int w, int h, int fps, int kbps, int threads, EncoderKind encoder)
    {
        var a = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", input, "-vf", $"scale={w}:{h}:flags=bicubic,fps={fps}" };
        CaptureArgs.AddEncoder(a, encoder, kbps, threads);
        a.AddRange(new[] { "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2", "-movflags", "+faststart", "-shortest", outPath });
        return a;
    }

    public static string WriteList(string workDir, List<string> segments, double firstInpoint)
    {
        var listPath = Path.Combine(workDir, "list_" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        var sb = new StringBuilder("ffconcat version 1.0\n");
        for (int i = 0; i < segments.Count; i++)
        {
            var p = segments[i].Replace("\\", "/").Replace("'", "'\\''");
            sb.Append("file '").Append(p).Append("'\n");
        }
        File.WriteAllText(listPath, sb.ToString(), new UTF8Encoding(false));
        return listPath;
    }

    /// <summary>Sessions left in "recording" state (crash, power loss) that still have readable segments.</summary>
    public static List<SessionJournal> FindRecoverable(AppPaths paths)
    {
        var result = new List<SessionJournal>();
        if (!Directory.Exists(paths.SessionsDir)) return result;
        foreach (var dir in Directory.GetDirectories(paths.SessionsDir))
        {
            var jp = JournalPath(dir);
            if (!File.Exists(jp)) continue;
            try
            {
                var j = JsonSerializer.Deserialize<SessionJournal>(File.ReadAllText(jp), JsonOptions);
                if (j == null || j.State != "recording") continue;
                var segs = CollectSegments(j, dir).Where(File.Exists).ToList();
                if (segs.Count == 0) continue;
                result.Add(j);
            }
            catch (Exception ex) { Log.Debug($"Journal unreadable in {Path.GetFileName(dir)}: {ex.Message}"); }
        }
        return result;
    }

    public static async Task<RecordOutcome> RecoverAsync(AppPaths paths, SessionJournal j)
    {
        var dir = SessionDir(paths, j.Id);
        var segs = CollectSegments(j, dir).Where(File.Exists).ToList();
        var outcome = await FinalizeAsync(j, segs, dir);
        if (outcome.Success)
        {
            j.State = "recovered";
            try
            {
                File.WriteAllText(JournalPath(dir), JsonSerializer.Serialize(j, JsonOptions));
                if (Directory.Exists(dir)) Directory.Delete(dir, true); // segments are copied into the final file; safe to clear
            }
            catch (Exception ex) { Log.Warn($"Recovery cleanup: {ex.Message}"); }
        }
        return outcome with { Recovered = true, Message = outcome.Success ? "Recovered a recording from the last session. " + outcome.Message : outcome.Message };
    }

    private static CaptureSpec CloneSpec(CaptureSpec s) => new()
    {
        Kind = s.Kind, Width = s.Width, Height = s.Height, Fps = s.Fps, SegmentSeconds = s.SegmentSeconds,
        Encoder = s.Encoder, VideoKbps = s.VideoKbps, AudioKbps = s.AudioKbps, Threads = s.Threads, WithAudio = s.WithAudio,
        AudioTone = s.AudioTone, FontFile = s.FontFile, WindowTitle = s.WindowTitle, Region = s.Region,
        MicrophoneDevice = s.MicrophoneDevice, LoopbackDevice = s.LoopbackDevice, HighMotion = s.HighMotion, ShowCursor = s.ShowCursor,
    };

    public async ValueTask DisposeAsync()
    {
        var c = _capture; _capture = null;
        if (c != null) await c.StopAsync();
    }
}
