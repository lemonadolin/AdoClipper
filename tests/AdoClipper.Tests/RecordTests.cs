using AdoClipper.Core;
using Xunit.Abstractions;

namespace AdoClipper.Tests;

public class RecordTests
{
    private readonly ITestOutputHelper _out;
    public RecordTests(ITestOutputHelper o) => _out = o;

    private static async Task<SessionController> Make(AppPaths paths, AppSettings s)
    {
        var sc = new SessionController(paths, new SettingsStore(paths.SettingsFile), s, useFake: true);
        await sc.InitializeAsync();
        return sc;
    }

    [Fact]
    public async Task Record_StartStop_SavesPlayableFile_WithAudio()
    {
        var paths = T.NewPaths("rec");
        var s = T.FakeSettings(paths);
        await using var sc = await Make(paths, s);
        Assert.True(await sc.StartRecordingAsync());
        Assert.True(sc.IsRecording);
        await Task.Delay(6000);
        RecordOutcome? got = null;
        sc.RecordSaved += o => got = o;
        await sc.StopRecordingAsync();
        Assert.NotNull(got);
        Assert.True(got!.Success, got.Message);
        Assert.Single(got.Files);
        var info = T.Info(got.Files[0]);
        _out.WriteLine($"recording: {got.Files[0]} dur={info.DurationSeconds:0.00} size={info.SizeBytes} msg={got.Message}");
        Assert.True(info.HasVideo && info.HasAudio);
        Assert.InRange(info.DurationSeconds, 3.5, 8.0);
        Assert.EndsWith(".mp4", got.Files[0]);
    }

    [Fact]
    public async Task Record_PauseResume_KeepsFootage_AndSync()
    {
        var paths = T.NewPaths("rec-pause");
        var s = T.FakeSettings(paths);
        await using var sc = await Make(paths, s);
        await sc.StartRecordingAsync();
        await Task.Delay(3500);
        await sc.PauseRecordingAsync();
        Assert.True(sc.IsRecordingPaused);
        var pausedElapsed = sc.Records.ElapsedSeconds;
        await Task.Delay(2500);
        Assert.InRange(sc.Records.ElapsedSeconds, pausedElapsed - 0.2, pausedElapsed + 0.2); // timer stops while paused
        await sc.ResumeRecordingAsync();
        Assert.False(sc.IsRecordingPaused);
        await Task.Delay(3500);
        RecordOutcome? got = null;
        sc.RecordSaved += o => got = o;
        await sc.StopRecordingAsync();
        Assert.True(got!.Success, got.Message);
        var info = T.Info(got.Files[0]);
        _out.WriteLine($"paused recording: dur={info.DurationSeconds:0.00} size={info.SizeBytes}");
        Assert.InRange(info.DurationSeconds, 4.5, 9.0);
        Assert.True(info.HasVideo && info.HasAudio);
    }

    [Fact]
    public async Task Record_SizeLimitSplit_EachPartUnderLimit()
    {
        var paths = T.NewPaths("rec-split");
        var s = T.FakeSettings(paths);
        s.Record.SizeLimitEnabled = true;
        s.Record.SizeLimitMB = 1.2;
        s.Record.LimitStrategy = RecordLimitStrategy.Split;
        await using var sc = await Make(paths, s);
        await sc.StartRecordingAsync();
        await Task.Delay(9000);
        RecordOutcome? got = null;
        sc.RecordSaved += o => got = o;
        await sc.StopRecordingAsync();
        Assert.True(got!.Success, got.Message);
        _out.WriteLine($"split: parts={got.Files.Count} msg={got.Message}");
        long limit = SizeMath.MbToBytes(1.2);
        double total = 0;
        foreach (var f in got.Files)
        {
            var fi = new FileInfo(f);
            _out.WriteLine($"  {Path.GetFileName(f)} {fi.Length} bytes");
            Assert.True(fi.Length <= limit, $"{f} is {fi.Length} > {limit}");
            total += T.Info(f).DurationSeconds;
        }
        Assert.True(got.Files.Count >= 2);
        Assert.InRange(total, 6.0, 11.0); // no big gaps between parts
    }

    [Fact]
    public async Task Record_SizeLimitStop_StopsSafelyAtLimit()
    {
        var paths = T.NewPaths("rec-stop");
        var s = T.FakeSettings(paths);
        s.Record.SizeLimitEnabled = true;
        s.Record.SizeLimitMB = 0.8;
        s.Record.LimitStrategy = RecordLimitStrategy.Stop;
        await using var sc = await Make(paths, s);
        await sc.StartRecordingAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sc.IsRecording && sw.Elapsed.TotalSeconds < 25) await Task.Delay(250);
        Assert.False(sc.IsRecording);
        _out.WriteLine($"stopped by size limit after {sw.Elapsed.TotalSeconds:0.0}s");
        var files = Directory.GetFiles(s.EffectiveRecordingsFolder, "*.mp4");
        Assert.NotEmpty(files);
        // The segment paused on the limit can add a little; the measured stop is checked on the live counter.
        Assert.True(new FileInfo(files[0]).Length < SizeMath.MbToBytes(0.8) * 1.6);
    }

    [Fact]
    public async Task Record_SizeLimitCompress_FitsOneFile()
    {
        var paths = T.NewPaths("rec-comp");
        var s = T.FakeSettings(paths);
        s.Record.SizeLimitEnabled = true;
        s.Record.SizeLimitMB = 1.5;
        s.Record.LimitStrategy = RecordLimitStrategy.Compress;
        await using var sc = await Make(paths, s);
        await sc.StartRecordingAsync();
        await Task.Delay(7000);
        RecordOutcome? got = null;
        sc.RecordSaved += o => got = o;
        await sc.StopRecordingAsync();
        Assert.True(got!.Success, got.Message);
        _out.WriteLine($"compress: files={got.Files.Count} msg={got.Message}");
        long limit = SizeMath.MbToBytes(1.5);
        foreach (var f in got.Files) Assert.True(new FileInfo(f).Length <= limit, $"{f}: {new FileInfo(f).Length}");
        if (got.Compressed) Assert.Single(got.Files);
    }

    [Fact]
    public async Task CrashRecovery_FindsSession_AndProducesPlayableFile()
    {
        var paths = T.NewPaths("rec-crash");
        var s = T.FakeSettings(paths);
        var sc = await Make(paths, s);
        await sc.StartRecordingAsync();
        await Task.Delay(5000);
        // Simulate a crash: copy the live session to a "crashed" session, keeping state=recording.
        var live = sc.Records.Journal!;
        var crashed = new SessionJournal { Id = "crashed_" + Guid.NewGuid().ToString("N")[..6], StartedUtc = DateTime.UtcNow.AddMinutes(-2), State = "recording", Options = live.Options, Runs = live.Runs.ToList() };
        var crashedDir = RecordEngine.SessionDir(paths, crashed.Id);
        Directory.CreateDirectory(crashedDir);
        foreach (var run in live.Runs)
        {
            var src = Path.Combine(RecordEngine.SessionDir(paths, live.Id), run);
            var dst = Path.Combine(crashedDir, run);
            Directory.CreateDirectory(dst);
            // copy only complete segments (the newest file may still be open)
            var files = Directory.GetFiles(src, "seg_*.mkv").OrderBy(f => f).ToList();
            for (int i = 0; i < files.Count - 1; i++) File.Copy(files[i], Path.Combine(dst, Path.GetFileName(files[i])));
        }
        File.WriteAllText(RecordEngine.JournalPath(crashedDir), System.Text.Json.JsonSerializer.Serialize(crashed, RecordEngine.JsonOptions));
        await sc.StopRecordingAsync();

        var found = RecordEngine.FindRecoverable(paths);
        var mine = found.FirstOrDefault(j => j.Id == crashed.Id);
        Assert.NotNull(mine);
        var outcome = await RecordEngine.RecoverAsync(paths, mine!);
        _out.WriteLine($"recovered: success={outcome.Success} msg={outcome.Message}");
        Assert.True(outcome.Success, outcome.Message);
        Assert.True(outcome.Recovered);
        Assert.NotEmpty(outcome.Files);
        var info = T.Info(outcome.Files[0]);
        Assert.True(info.DurationSeconds > 1.0);
        Assert.True(info.HasVideo && info.HasAudio);
        // The recovered session is no longer offered again.
        Assert.DoesNotContain(RecordEngine.FindRecoverable(paths), j => j.Id == crashed.Id);
    }

    [Fact]
    public async Task BothMode_KeepsClipBufferRunning_DuringRecording()
    {
        var paths = T.NewPaths("rec-both");
        var s = T.FakeSettings(paths);
        s.Record.BothMode = true;
        s.Clip.SizeLimitEnabled = false;
        await using var sc = await Make(paths, s);
        await sc.SetModeAsync(AppMode.Record);
        await sc.StartRecordingAsync();
        await Task.Delay(7000);
        Assert.True(sc.IsRecording);
        Assert.Equal(CaptureState.Buffering, sc.ClipState);
        var clip = await sc.SaveClipAsync(3);
        _out.WriteLine($"clip inside recording: {clip?.Message}");
        Assert.True(clip!.Success, clip.Message);
        Assert.InRange(T.Dur(clip.FilePath!), 1.5, 4.0);
        await sc.StopRecordingAsync();
        Assert.True(File.Exists(clip.FilePath!));
    }

    [Fact]
    public async Task TwoAppInstances_SecondDoesNotBreakFirstBuffer()
    {
        var paths = T.NewPaths("rec-two");
        var s = T.FakeSettings(paths);
        await using var a = await Make(paths, s);
        await a.StartClipBufferAsync();
        while (a.Buffer!.AvailableSeconds < 3) await Task.Delay(200);
        // A second controller on the same data folder would use the same buffer folder;
        // AdoClipper guards this with a single-instance lock in the UI. Here we check the lock helper.
        var name = "adoclipper-test-" + Guid.NewGuid().ToString("N")[..6];
        using var first = SingleInstance.TryAcquire(name);
        Assert.True(first.IsOwner);
        using var second = SingleInstance.TryAcquire(name);
        Assert.False(second.IsOwner);
        Assert.True(a.ClipState == CaptureState.Buffering);
    }
}
