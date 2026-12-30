namespace AdoClipper.Core;

public sealed record PeekFrame(string Path, double OffsetSeconds);

public sealed record PeekInfo(IReadOnlyList<PeekFrame> Frames, double SavedDurationSeconds, double StartSecondsAgo, string Label, string? Note, int Width, int Height);

/// <summary>
/// Reads only the first 3 small frames of a clip that is about to be saved.
/// Runs at low priority and never decodes the whole clip.
/// </summary>
public sealed class RewindPeekService
{
    public const int FrameCount = 3;
    public const int ThumbWidth = 320;

    /// <summary>Describe where the clip starts, in words, without touching any file.</summary>
    public static PeekInfo Describe(IReadOnlyList<string> framePaths, double savedDuration, bool shortened)
    {
        var frames = new List<PeekFrame>();
        for (int i = 0; i < framePaths.Count; i++) frames.Add(new PeekFrame(framePaths[i], i));
        var label = $"Clip starts here: {Naming.FormatDuration(savedDuration)} ago";
        string? note = shortened ? "The size limit shortened this clip from the start." : null;
        return new PeekInfo(frames, savedDuration, savedDuration, label, note, 0, 0);
    }

    /// <summary>Extract up to 3 small frames at +0 s, +1 s and +2 s from the start of the clip.</summary>
    public async Task<PeekInfo> ExtractAsync(IReadOnlyList<SegmentInfo> segments, double trimFromStart, double durationSeconds,
        string workDir, bool shortened, int offsetCount = FrameCount, CancellationToken ct = default)
    {
        Directory.CreateDirectory(workDir);
        var (trimmed, inpoint) = ClipSaveService.ApplyTrim(segments, trimFromStart);
        var results = new List<PeekFrame>();
        if (trimmed.Count == 0) return new PeekInfo(results, durationSeconds, durationSeconds, $"Clip starts here: {Naming.FormatDuration(durationSeconds)} ago", null, 0, 0);

        // Which segment contains offset k seconds into the clip, and at what time inside that segment?
        var tasks = new List<Task>();
        var paths = new string?[offsetCount];
        for (int k = 0; k < offsetCount; k++)
        {
            int idx = k;
            double offset = idx; // 0, 1, 2 seconds into the clip
            if (offset > durationSeconds - 0.05) { paths[idx] = null; continue; }
            var (seg, time) = Locate(trimmed, inpoint, offset);
            if (seg == null) { paths[idx] = null; continue; }
            var outPath = Path.Combine(workDir, $"peek_{idx}.jpg");
            paths[idx] = outPath;
            tasks.Add(Task.Run(async () =>
            {
                var args = new[]
                {
                    "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                    "-ss", time.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    "-i", seg.Path, "-frames:v", "1", "-vf", $"scale={ThumbWidth}:-2:flags=bilinear", "-q:v", "6", "-threads", "2", outPath
                };
                await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 8000, true, ct);
            }, ct));
        }
        try { await Task.WhenAll(tasks); } catch (Exception ex) { Log.Debug($"Peek frame job: {ex.Message}"); }
        for (int k = 0; k < offsetCount; k++)
        {
            var p = paths[k];
            if (p != null && File.Exists(p) && new FileInfo(p).Length > 0) results.Add(new PeekFrame(p, k));
        }
        var label = $"Clip starts here: {Naming.FormatDuration(durationSeconds)} ago";
        string? note = shortened ? "The size limit shortened this clip from the start." : null;
        return new PeekInfo(results, durationSeconds, durationSeconds, label, note, 0, 0);
    }

    private static (SegmentInfo? Seg, double Time) Locate(IReadOnlyList<SegmentInfo> trimmed, double inpoint, double offsetIntoClip)
    {
        double pos = inpoint + offsetIntoClip;
        foreach (var s in trimmed)
        {
            if (pos < s.DurationSeconds - 0.02) return (s, Math.Max(0, pos));
            pos -= s.DurationSeconds;
        }
        return (null, 0);
    }
}
