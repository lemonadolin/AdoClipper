using AdoClipper.Core;
using Xunit.Abstractions;

namespace AdoClipper.Tests;

/// <summary>
/// The mandatory size limit matrix: durations 1, 30, 60, 120 and 300 s x limits 5, 10, 25 and 100 MB
/// with high-motion noisy test video. Off by default because it takes a long time;
/// run with ADO_FULL_MATRIX=1 (see tools/run-size-matrix.sh).
/// </summary>
public class SizeMatrixTests
{
    private readonly ITestOutputHelper _out;
    public SizeMatrixTests(ITestOutputHelper o) => _out = o;

    public static IEnumerable<object[]> Matrix()
    {
        foreach (var d in new[] { 1, 30, 60, 120, 300 })
            foreach (var mb in new[] { 5, 10, 25, 100 })
                yield return new object[] { d, mb };
    }

    private static readonly Dictionary<int, string> FootageCache = new();

    private static async Task<string> Footage(int seconds)
    {
        if (FootageCache.TryGetValue(seconds, out var cached) && File.Exists(cached)) return cached;
        var dir = Path.Combine(T.Root, "matrix");
        Directory.CreateDirectory(dir);
        var path = await T.MakeFootage(dir, $"noisy_{seconds}s.mp4", seconds, 640, 360, 30, audio: true, noise: true, crf: 20);
        FootageCache[seconds] = path;
        return path;
    }

    private static async Task<SegmentBuffer> SegmentedBuffer(string footage, int segSeconds = 2)
    {
        var dir = T.NewDir("matrix-buf");
        var runDir = Path.Combine(dir, "run_001");
        Directory.CreateDirectory(runDir);
        var r = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", footage, "-c", "copy", "-map", "0:v:0", "-map", "0:a:0?",
            "-f", "segment", "-segment_time", segSeconds.ToString(), "-reset_timestamps", "1", "-segment_format", "matroska",
            Path.Combine(runDir, "seg_%06d.mkv")
        }, 300_000);
        if (!r.Ok) throw new Exception("segment failed: " + r.LastErrorLines);
        // Marker file so every real segment counts as complete.
        File.WriteAllBytes(Path.Combine(runDir, "seg_999999.mkv"), Array.Empty<byte>());
        var buf = new SegmentBuffer(dir, 600, segSeconds);
        await buf.PollOnceAsync();
        return buf;
    }

    [Fact]
    public void Matrix_IsComplete()
    {
        var m = Matrix().ToList();
        Assert.Equal(20, m.Count);
    }

    [SkippableMatrixTheory]
    [MemberData(nameof(Matrix))]
    public async Task SizeLimit_NeverExceeded_Playable_RightLength(int duration, double limitMb)
    {
        var footage = await Footage(duration);
        var buf = await SegmentedBuffer(footage);
        Assert.True(buf.TotalDuration > duration - 3, $"buffer had {buf.TotalDuration:0.0}s for {duration}s footage");
        var outDir = T.NewDir("matrix-out");
        long limit = SizeMath.MbToBytes(limitMb);
        var req = new SaveRequest(duration, limit, QualityPriority.Balanced, outDir, "StressGame", "{game}_{duration}", SubfolderMode.None, false, 2);
        var outcome = await new ClipSaveService().SaveAsync(buf, req);
        _out.WriteLine($"matrix {duration}s @ {limitMb} MB: success={outcome.Success} size={outcome.SizeBytes} ({SizeMath.BytesToMb(outcome.SizeBytes):0.00} MB) reencoded={outcome.ReEncoded} shortened={outcome.ShortenedFromStart} dur={outcome.SavedDurationSeconds:0.00} msg={outcome.Message}");
        if (duration <= 120 || limitMb >= 5)
        {
            Assert.True(outcome.Success, outcome.Message);
            var fi = new FileInfo(outcome.FilePath!);
            Assert.True(fi.Length <= limit, $"{duration}s@{limitMb}MB produced {fi.Length} bytes");
            var info = T.Info(outcome.FilePath!);
            Assert.True(info.HasVideo, "no video stream");
            Assert.True(info.DurationSeconds > 0.2, $"duration {info.DurationSeconds}");
            double expected = outcome.SavedDurationSeconds;
            Assert.InRange(info.DurationSeconds, expected - 1.0, expected + 1.0);
            if (!outcome.ShortenedFromStart)
                Assert.InRange(info.DurationSeconds, duration - 2.2, duration + 0.5);
        }
        else
        {
            // Extreme corner (300 s in 5 MB): either it fits or it is shortened; never oversized.
            if (outcome.Success) Assert.True(new FileInfo(outcome.FilePath!).Length <= limit);
        }
    }
}

/// <summary>Runs only when ADO_FULL_MATRIX=1, so the normal test run stays quick.</summary>
public sealed class SkippableMatrixTheoryAttribute : TheoryAttribute
{
    public SkippableMatrixTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("ADO_FULL_MATRIX") != "1") Skip = "Set ADO_FULL_MATRIX=1 to run the full size-limit matrix.";
    }
}
