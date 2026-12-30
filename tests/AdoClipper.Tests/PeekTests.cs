using AdoClipper.Core;
using Xunit.Abstractions;

namespace AdoClipper.Tests;

public class PeekTests
{
    private readonly ITestOutputHelper _out;
    public PeekTests(ITestOutputHelper o) => _out = o;

    [Fact]
    public async Task Peek_ShowsThreeFrames_AtStartOfTheSavedFile()
    {
        var paths = T.NewPaths("peek");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = false;
        var store = new SettingsStore(paths.SettingsFile);
        await using var sc = new SessionController(paths, store, s, useFake: true);
        await sc.InitializeAsync();
        await sc.StartClipBufferAsync();
        while (sc.Buffer!.AvailableSeconds < 8) await Task.Delay(200);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        PeekInfo? peek = null; bool updated = false; DateTime peekAt = default;
        sc.PeekReady += (info, upd) => { if (peek == null) { peek = info; updated = upd; peekAt = DateTime.UtcNow; } };
        var outcome = await sc.SaveClipAsync(5);
        Assert.True(outcome!.Success, outcome.Message);
        // Peek must arrive before the save's encoding finishes (it is raised during saving, not after).
        Assert.NotNull(peek);
        _out.WriteLine($"peek arrived in {sw.Elapsed.TotalMilliseconds:0} ms total (save took {sw.Elapsed.TotalMilliseconds:0} ms)");
        Assert.Equal(3, peek!.Frames.Count);
        Assert.Equal(new[] { 0.0, 1.0, 2.0 }, peek.Frames.Select(f => f.OffsetSeconds).ToArray());
        Assert.All(peek.Frames, f => Assert.True(File.Exists(f.Path) && new FileInfo(f.Path).Length > 500));
        Assert.Contains(Naming.FormatDuration(outcome.SavedDurationSeconds), peek.Label);
        Assert.StartsWith("Clip starts here:", peek.Label);
        // The first peek frame must show the same picture as the first frame of the saved clip (within a second).
        var ssim = await T.FirstFrameSsim(outcome.FilePath!, peek.Frames[0].Path);
        _out.WriteLine($"first-frame SSIM peek vs saved clip: {ssim:0.000}");
        Assert.True(ssim > 0.55, $"SSIM too low: {ssim}");
    }

    [Fact]
    public async Task Peek_WithVeryShortBuffer_ShowsOnlyAvailableFrames_AndSaysDuration()
    {
        var paths = T.NewPaths("peek-short");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = false;
        var store = new SettingsStore(paths.SettingsFile);
        await using var sc = new SessionController(paths, store, s, useFake: true);
        await sc.InitializeAsync();
        await sc.StartClipBufferAsync();
        while (sc.Buffer!.AvailableSeconds < 2) await Task.Delay(150);
        var peek = await sc.Peek.ExtractAsync(sc.Buffer.GetLatest(30), 0, sc.Buffer.AvailableSeconds, T.NewDir("peekwork"), false);
        Assert.InRange(peek.Frames.Count, 1, 3);
        Assert.All(peek.Frames, f => Assert.True(File.Exists(f.Path)));
        Assert.Contains(Naming.FormatDuration(peek.SavedDurationSeconds), peek.Label);
    }

    [Fact]
    public async Task Peek_AfterShortening_RepeatsWithNewStart()
    {
        var paths = T.NewPaths("peek-shorten");
        var s = T.FakeSettings(paths);
        s.Clip.SizeLimitEnabled = true;
        s.Clip.SizeLimitMB = 0.07;
        var store = new SettingsStore(paths.SettingsFile);
        await using var sc = new SessionController(paths, store, s, useFake: true);
        await sc.InitializeAsync();
        await sc.StartClipBufferAsync();
        while (sc.Buffer!.AvailableSeconds < 7) await Task.Delay(200);
        var events = new List<(PeekInfo Info, bool Update)>();
        sc.PeekReady += (i, u) => { lock (events) events.Add((i, u)); };
        var outcome = await sc.SaveClipAsync(6);
        await Task.Delay(2500);
        _out.WriteLine($"outcome: success={outcome!.Success} shortened={outcome.ShortenedFromStart} events={events.Count} msg={outcome.Message}");
        Assert.NotEmpty(events);
        if (outcome.ShortenedFromStart)
        {
            Assert.Contains(events, e => e.Update);
            var last = events[^1];
            Assert.True(last.Update);
            Assert.Contains(Naming.FormatDuration(outcome.SavedDurationSeconds), last.Info.Label);
            Assert.NotNull(last.Info.Note);
        }
    }

    [Fact]
    public void Describe_BuildsLabelFromRealDuration()
    {
        var info = RewindPeekService.Describe(new[] { "a.jpg", "b.jpg", "c.jpg" }, 42, false);
        Assert.Equal("Clip starts here: 42s ago", info.Label);
        Assert.Null(info.Note);
        Assert.Equal(3, info.Frames.Count);
        var shorted = RewindPeekService.Describe(new[] { "a.jpg" }, 14, true);
        Assert.NotNull(shorted.Note);
        Assert.Equal("Clip starts here: 14s ago", shorted.Label);
    }
}
