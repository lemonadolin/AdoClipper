namespace AdoClipper.Core;

public enum QualityPriority { Balanced, Sharpness, Smoothness }

public enum QualityRating { Blurry = 0, Okay = 1, Good = 2, Great = 3 }

/// <summary>How one MB is counted everywhere in AdoClipper (spec: 1 MB = 1,000,000 bytes).</summary>
public static class SizeMath
{
    public const long BytesPerMB = 1_000_000L;
    public const int DefaultAudioKbps = 128;
    public const double SafeFactor = 0.95;

    public static long MbToBytes(double mb) => (long)Math.Round(mb * BytesPerMB);
    public static double BytesToMb(long bytes) => bytes / (double)BytesPerMB;

    /// <summary>Total bitrate (video + audio) that fills the limit in the given time, with 5% safety margin.</summary>
    public static int TargetTotalKbps(long limitBytes, double seconds)
    {
        if (seconds <= 0) return 0;
        return (int)Math.Floor(limitBytes * 8.0 * SafeFactor / seconds / 1000.0);
    }

    /// <summary>Video bitrate budget per spec: (limit*8*0.95/duration) - audio.</summary>
    public static int VideoKbps(long limitBytes, double seconds, int audioKbps = DefaultAudioKbps)
    {
        int total = TargetTotalKbps(limitBytes, seconds);
        return Math.Max(32, total - audioKbps);
    }

    public static double BitsPerPixelPerFrame(int videoKbps, int width, int height, int fps)
        => videoKbps * 1000.0 / (width * (double)height * fps);

    public static QualityRating Rate(double bpp) => bpp switch
    {
        >= 0.15 => QualityRating.Great,
        >= 0.08 => QualityRating.Good,
        >= 0.042 => QualityRating.Okay,
        _ => QualityRating.Blurry,
    };

    public static string RatingText(QualityRating r) => r switch
    {
        QualityRating.Great => "Great",
        QualityRating.Good => "Good",
        QualityRating.Okay => "Okay",
        _ => "Blurry",
    };

    private record Candidate(int W, int H, int Fps);

    private static readonly Candidate[] BalancedCandidates =
    {
        new(1280, 720, 60), new(1280, 720, 30), new(1024, 576, 60), new(1920, 1080, 30),
        new(1024, 576, 30), new(854, 480, 60), new(854, 480, 30), new(640, 360, 30), new(480, 270, 30),
    };

    private static readonly Candidate[] SharpnessCandidates =
    {
        new(1920, 1080, 30), new(1600, 900, 30), new(1280, 720, 30), new(1024, 576, 30),
        new(854, 480, 30), new(640, 360, 30), new(480, 270, 30),
    };

    private static readonly Candidate[] SmoothnessCandidates =
    {
        new(1280, 720, 60), new(1024, 576, 60), new(854, 480, 60), new(640, 360, 60),
        new(640, 360, 30), new(480, 270, 30),
    };

    /// <summary>Pick resolution and FPS that look acceptable inside the bitrate budget.</summary>
    public static SizePlan Plan(long limitBytes, double seconds, QualityPriority priority,
        int sourceWidth = 0, int sourceHeight = 0, int sourceFps = 0, int audioKbps = DefaultAudioKbps)
    {
        if (seconds <= 0) seconds = 1;
        // Very small limits over long durations leave no room for 128 kbps audio:
        // lower the audio bitrate instead of shortening the clip or going negative.
        int totalKbps = TargetTotalKbps(limitBytes, seconds);
        int chosenAudio = audioKbps;
        if (totalKbps - chosenAudio < 64)
        {
            chosenAudio = Math.Max(32, Math.Min(audioKbps, (int)(totalKbps * 0.3)));
            if (totalKbps <= 48) chosenAudio = 32;
        }
        audioKbps = chosenAudio;
        var videoKbps = VideoKbps(limitBytes, seconds, audioKbps);
        var list = priority switch
        {
            QualityPriority.Sharpness => SharpnessCandidates,
            QualityPriority.Smoothness => SmoothnessCandidates,
            _ => BalancedCandidates,
        };

        // Never upscale past the source.
        IEnumerable<Candidate> usable = list;
        if (sourceWidth > 0 && sourceHeight > 0)
        {
            var capped = list.Where(c => c.W <= sourceWidth && c.H <= sourceHeight).ToList();
            if (capped.Count > 0) usable = capped;
        }
        if (sourceFps > 0) usable = usable.Where(c => c.Fps <= Math.Max(30, sourceFps));

        Candidate? best = null;
        foreach (var c in usable)
        {
            double bpp = BitsPerPixelPerFrame(videoKbps, c.W, c.H, c.Fps);
            if (Rate(bpp) >= QualityRating.Okay) { best = c; break; }
        }
        if (best == null)
        {
            // Nothing meets "Okay": use the last (smallest) candidate.
            var all = usable.ToList();
            best = all.Count > 0 ? all[^1] : new Candidate(640, 360, 30);
            if (sourceWidth is > 0 and <= 640 && sourceHeight > 0) best = new Candidate(sourceWidth & ~1, sourceHeight & ~1, 30);
        }
        var b = best;
        double finalBpp = BitsPerPixelPerFrame(videoKbps, b.W, b.H, b.Fps);
        return new SizePlan(b.W, b.H, b.Fps, videoKbps, audioKbps, limitBytes, seconds, RatingText(Rate(finalBpp)), finalBpp);
    }

    public static string Describe(SizePlan p)
    {
        var s = p.DurationSeconds >= 60 && Math.Abs(p.DurationSeconds % 60) < 0.5
            ? $"{p.DurationSeconds / 60:0} min"
            : $"{p.DurationSeconds:0} s";
        return $"{s} at {BytesToMb(p.LimitBytes):0.#} MB → about {p.Height}p{p.Fps}, {p.Rating}";
    }
}

public sealed record SizePlan(int Width, int Height, int Fps, int VideoKbps, int AudioKbps,
    long LimitBytes, double DurationSeconds, string Rating, double BitsPerPixelPerFrame);
