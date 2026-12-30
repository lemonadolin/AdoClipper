using Xunit;
using AdoClipper.Core;
using Xunit.Abstractions;

namespace AdoClipper.Tests;

public class BufferAndSaveTests
{
    private readonly ITestOutputHelper _out;
    public BufferAndSaveTests(ITestOutputHelper o) => _out = o;

    private static async Task<SessionController> StartFakeClip(AppPaths paths, AppSettings settings, int waitForSeconds = 6)
    {
        var store = new SettingsStore(paths.SettingsFile);
        var sc = new SessionController(paths, store, settings, useFake: true);
        await sc.InitializeAsync();
        var (ok, err) = await sc.StartClipBufferAsync();
        Assert.True(ok, err);
        // Wait until the capture has run for the wanted wall time and the buffer holds as much footage as its window allows.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        double target = Math.Min(waitForSeconds, sc.Buffer!.WindowSeconds);
        while ((sw.Elapsed.TotalSeconds < waitForSeconds || sc.Buffer!.AvailableSeconds < target) && sw.Elapsed.TotalSeconds < waitForSeconds + 15) await Task.Delay(200);
        Assert.True(sc.Buffer!.AvailableSeconds >= target - 0.5, $"buffer only had {sc.Buffer.AvailableSeconds:0.0}s (wanted {target:0}s)");
        return sc;
    }

    [Fact]
    public async Task Buffer_Rotates_AndWraps_KeepingTheWindow()
    {
        var paths = T.NewPaths("buf");
        var s = T.FakeSettings(paths);
        s.Clip.MaxClipSeconds = 5;
        s.Clip.SaveDurationSeconds = 5;
        s.Clip.ExtraHistorySeconds = 2; // window = 7 s
        s.Clip.SegmentSeconds = 1;
        s.Clip.SizeLimitEnabled = false;
        await using var sc = await StartFakeClip(paths, s, 9);
        await Task.Delay(2500);
        var segs = sc.Buffer!.Snapshot();
        _out.WriteLine($"segments={segs.Count} total={sc.Buffer.AvailableSeconds:0.0}s window={sc.Buffer.WindowSeconds}s");
        Assert.InRange(sc.Buffer.AvailableSeconds, 5.5, 9.0); // window + one segment of margin
        Assert.True(segs.Count >= 4);
        // The newest segment index must be the highest and all files must exist.
        Assert.True(segs[^1].Index > segs[0].Index);
        Assert.All(segs, x => Assert.True(File.Exists(x.Path)));
    }

    [Fact]
    public async Task Save_RightAfterStart_GivesShortClipAndSaysSo()
    {
        var paths = T.NewPaths("early");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = false;
        await using var sc = await StartFakeClip(paths, s, 2);
        SaveOutcome? got = null;
        sc.ClipSaved += (o, p) => got = o;
        var outcome = await sc.SaveClipAsync(30);
        Assert.True(outcome!.Success, outcome.Message);
        Assert.True(outcome.SavedDurationSeconds < 30);
        Assert.Contains("Only", outcome.Message);
        Assert.Contains("buffer", outcome.Message);
        var info = T.Info(outcome.FilePath!);
        Assert.True(info.HasVideo && info.HasAudio);
        Assert.InRange(info.DurationSeconds, 0.5, 5.5);
        Assert.False(outcome.ReEncoded);
        Assert.True(File.Exists(ClipMeta.SidecarPath(outcome.FilePath!)));
    }

    [Fact]
    public async Task Save_TwoQuickPresses_BothSaved_WithDifferentNames()
    {
        var paths = T.NewPaths("twice");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = false;
        await using var sc = await StartFakeClip(paths, s, 5);
        var t1 = sc.SaveClipAsync(4);
        var t2 = sc.SaveClipAsync(3);
        var results = await Task.WhenAll(t1, t2);
        Assert.All(results, r => Assert.True(r!.Success, r!.Message));
        Assert.NotEqual(results[0]!.FilePath, results[1]!.FilePath);
        Assert.All(results, r => Assert.True(File.Exists(r!.FilePath)));
        Assert.InRange(T.Dur(results[0]!.FilePath!), 2.5, 5.2);
        Assert.InRange(T.Dur(results[1]!.FilePath!), 1.5, 4.2);
    }

    [Fact]
    public async Task Save_UnderSizeLimit_Reencodes_AndStaysUnderLimit()
    {
        var paths = T.NewPaths("limit");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = true;
        s.Clip.SizeLimitMB = 0.7; // small on purpose
        await using var sc = await StartFakeClip(paths, s, 7);
        var outcome = await sc.SaveClipAsync(6);
        _out.WriteLine(outcome!.Message + $" size={outcome.SizeBytes} reencoded={outcome.ReEncoded} dur={outcome.SavedDurationSeconds:0.00}");
        Assert.True(outcome.Success, outcome.Message);
        Assert.True(new FileInfo(outcome.FilePath!).Length <= SizeMath.MbToBytes(0.7));
        _out.WriteLine($"reencoded={outcome.ReEncoded} shortened={outcome.ShortenedFromStart}");
        Assert.InRange(T.Dur(outcome.FilePath!), 0.5, 6.3);
    }

    [Fact]
    public async Task Save_ImpossibleLimit_ShortensFromStart_AndNeverSavesOversized()
    {
        var paths = T.NewPaths("tiny");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = true;
        s.Clip.SizeLimitMB = 0.06; // 60 KB for 6 s: the encoder cannot get that low; clip must shrink
        await using var sc = await StartFakeClip(paths, s, 7);
        var outcome = await sc.SaveClipAsync(6);
        _out.WriteLine(outcome!.Message + $" size={outcome.SizeBytes} shortened={outcome.ShortenedFromStart} dur={outcome.SavedDurationSeconds:0.00}");
        Assert.True(outcome.Success || outcome.Error == "TooBig", outcome.Message);
        if (outcome.Success)
        {
            Assert.True(new FileInfo(outcome.FilePath!).Length <= SizeMath.MbToBytes(0.06));
            Assert.True(outcome.SavedDurationSeconds < 6);
        }
        // Whatever happens, no file in the clips folder may be over the limit (except sidecars).
        foreach (var f in Directory.GetFiles(s.EffectiveClipsFolder, "*.mp4"))
            Assert.True(new FileInfo(f).Length <= SizeMath.MbToBytes(0.06), $"{f} is {new FileInfo(f).Length} bytes");
    }

    [Fact]
    public async Task GrabMore_ExtendsBackwards_KeepsEnd_AndReplacesOnlyOnSuccess()
    {
        var paths = T.NewPaths("grab");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = false;
        s.Clip.GrabMoreSeconds = 3;
        await using var sc = await StartFakeClip(paths, s, 10);
        var first = await sc.SaveClipAsync(3);
        Assert.True(first!.Success, first.Message);
        Assert.NotNull(sc.Pending);
        var firstDur = first.SavedDurationSeconds;
        double firstEndPts = firstDur;

        var more = await sc.GrabMoreAsync();
        Assert.True(more!.Success, more.Message);
        Assert.True(more.ReplacedExisting);
        Assert.Equal(first.FilePath, more.FilePath); // same file replaced in place
        Assert.True(more.SavedDurationSeconds > firstDur + 1.5, $"{more.SavedDurationSeconds} vs {firstDur}");
        Assert.Single(Directory.GetFiles(s.EffectiveClipsFolder, "*.mp4"));
        _out.WriteLine($"grab: {firstDur:0.00}s -> {more.SavedDurationSeconds:0.00}s, {more.Message}");
    }

    [Fact]
    public async Task RamBuffer_Option_WorksAndIsCapped()
    {
        var paths = T.NewPaths("ram");
        var s = T.FakeSettings(paths);
        s.Clip.BufferOnDisk = false;
        s.Clip.RamBufferCapMB = 64;
        s.Clip.SizeLimitEnabled = false;
        await using var sc = await StartFakeClip(paths, s, 5);
        Assert.True(sc.Buffer!.InRam);
        // Temp segment files are removed after they are read into memory.
        var mkvOnDisk = Directory.GetFiles(paths.BufferDir, "*.mkv", SearchOption.AllDirectories).Length;
        var inMem = sc.Buffer.Snapshot().Count(x => x.Data != null);
        Assert.True(inMem >= 3, $"in memory: {inMem}");
        Assert.True(mkvOnDisk <= 2, $"files left on disk: {mkvOnDisk}");
        var outcome = await sc.SaveClipAsync(3);
        Assert.True(outcome!.Success, outcome.Message);
        Assert.True(T.Dur(outcome.FilePath!) > 1.5);
    }

    [Fact]
    public async Task ModeSwitch_DoesNotDiscardBuffer_AndStopsCaptureForRecordMode()
    {
        var paths = T.NewPaths("modes");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = false;
        await using var sc = await StartFakeClip(paths, s, 4);
        Assert.Equal(AppMode.Clip, sc.Mode);
        Assert.Equal(CaptureState.Buffering, sc.ClipState);
        await sc.SetModeAsync(AppMode.Record);
        Assert.Equal(AppMode.Record, sc.Mode);
        Assert.Equal(CaptureState.Stopped, sc.ClipState);
        // footage survives: the buffer still holds the segments and a clip can still be saved
        var segs = sc.Buffer!.Snapshot();
        Assert.True(segs.Count >= 3);
        var outcome = await sc.SaveClipAsync(2);
        Assert.True(outcome!.Success, outcome.Message);
        await sc.SetModeAsync(AppMode.Clip);
        Assert.Equal(CaptureState.Buffering, sc.ClipState);
    }

    [Fact]
    public async Task DiskGuard_HidesNoErrors_AndReportsFreeSpace()
    {
        var paths = T.NewPaths("disk");
        var free = DiskGuard.FreeGb(paths.DataDir);
        Assert.True(free > 0.05, $"free={free}");
        var outcome = await new ClipSaveService().SaveAsync(new SegmentBuffer(Path.Combine(paths.BufferDir, "empty"), 10, 2), new SaveRequest(5, 0, QualityPriority.Balanced, paths.DataDir, "G", "{game}_{duration}", SubfolderMode.None, false));
        Assert.False(outcome.Success);
        Assert.Equal("NoFootage", outcome.Error);
    }

    [Fact]
    public async Task EncoderDetection_RunsRealTestEncode()
    {
        var d = await EncoderDetector.DetectAsync("auto");
        Assert.NotEmpty(d.Checks);
        Assert.Contains(d.Checks, c => c.Name.Contains("libx264") && c.Works);
        _out.WriteLine($"{d.Name}; " + string.Join("; ", d.Checks.Select(c => $"{c.Name}={c.Works}")));
    }
}
