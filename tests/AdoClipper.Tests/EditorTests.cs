using AdoClipper.Core;
using Xunit.Abstractions;

namespace AdoClipper.Tests;

public class EditorTests
{
    private readonly ITestOutputHelper _out;
    public EditorTests(ITestOutputHelper o) => _out = o;

    private static async Task<(string Path, MediaInfo Info)> Source(double seconds = 10)
    {
        var dir = T.NewDir("edit-src");
        var path = await T.MakeFootage(dir, "src.mp4", seconds, 640, 360, 30);
        return (path, T.Info(path));
    }

    private static EditorExportOptions Opt(string path, EditorExportMode mode = EditorExportMode.Precise, long limit = 0) => new()
    {
        Mode = mode, OutputPath = path, LimitBytes = limit, FontFile = T.FontFile, Threads = 2,
    };

    [Fact]
    public async Task CutMiddle_Precise_JoinsRest_AndOriginalIsUnchanged()
    {
        var (src, info) = await Source(10);
        var before = T.Sha(src);
        var state = new EditorState { Sources = { src }, Ranges = { new MediaRange(0, 0, 3), new MediaRange(0, 6, 9) } };
        var outPath = Path.Combine(T.NewDir("edit-out"), "cut.mp4");
        var res = await new EditorService().ExportAsync(state, new[] { info }, Opt(outPath));
        Assert.True(res.Success, res.Message);
        var outInfo = T.Info(outPath);
        _out.WriteLine($"middle cut precise: dur={outInfo.DurationSeconds:0.00} size={outInfo.SizeBytes}");
        Assert.InRange(outInfo.DurationSeconds, 5.4, 6.6);
        Assert.True(outInfo.HasVideo && outInfo.HasAudio);
        Assert.Equal(before, T.Sha(src)); // never modifies the original
    }

    [Fact]
    public async Task CutStartAndEnd_FastMode_CopiesWithoutReencode()
    {
        var (src, info) = await Source(10);
        var state = new EditorState { Sources = { src }, Ranges = { new MediaRange(0, 2, 7) } };
        var outPath = Path.Combine(T.NewDir("edit-out"), "fast.mp4");
        var res = await new EditorService().ExportAsync(state, new[] { info }, Opt(outPath, EditorExportMode.Fast));
        Assert.True(res.Success, res.Message);
        Assert.False(res.ReEncoded);
        Assert.True(res.KeyframeSnapped);
        Assert.Contains("snap", res.Message, StringComparison.OrdinalIgnoreCase);
        var outInfo = T.Info(outPath);
        _out.WriteLine($"fast cut: dur={outInfo.DurationSeconds:0.00}, msg={res.Message}");
        Assert.InRange(outInfo.DurationSeconds, 3.5, 6.5); // snapping is allowed to move the cut a little
    }

    [Fact]
    public async Task Merge_TwoClips_AddsUpDuration()
    {
        var dir = T.NewDir("edit-merge");
        var a = await T.MakeFootage(dir, "a.mp4", 4, 640, 360, 30);
        var b = await T.MakeFootage(dir, "b.mp4", 5, 640, 360, 30);
        var state = new EditorState { Sources = { a, b } };
        var outPath = Path.Combine(T.NewDir("edit-out"), "merged.mp4");
        var res = await new EditorService().ExportAsync(state, new[] { T.Info(a), T.Info(b) }, Opt(outPath));
        Assert.True(res.Success, res.Message);
        var info = T.Info(outPath);
        _out.WriteLine($"merged: dur={info.DurationSeconds:0.00}");
        Assert.InRange(info.DurationSeconds, 7.5, 9.6);
    }

    [Fact]
    public async Task ExportWithSizeLimit_StaysUnderLimit()
    {
        var (src, info) = await Source(8);
        var state = new EditorState { Sources = { src } };
        long limit = 400_000;
        var outPath = Path.Combine(T.NewDir("edit-out"), "limited.mp4");
        var res = await new EditorService().ExportAsync(state, new[] { info }, Opt(outPath, EditorExportMode.Precise, limit));
        _out.WriteLine($"limited export: success={res.Success} size={(res.Success ? new FileInfo(outPath).Length : 0)} msg={res.Message}");
        Assert.True(res.Success, res.Message);
        Assert.True(new FileInfo(outPath).Length <= limit);
    }

    [Fact]
    public async Task SpeedUp_DoublesSpeed_HalvesDuration()
    {
        var (src, info) = await Source(8);
        var state = new EditorState { Sources = { src }, Ranges = { new MediaRange(0, 0, 6) }, Speed = 2.0 };
        var outPath = Path.Combine(T.NewDir("edit-out"), "speed.mp4");
        var res = await new EditorService().ExportAsync(state, new[] { info }, Opt(outPath));
        Assert.True(res.Success, res.Message);
        var outInfo = T.Info(outPath);
        _out.WriteLine($"2x speed: dur={outInfo.DurationSeconds:0.00}");
        Assert.InRange(outInfo.DurationSeconds, 2.4, 3.6);
    }

    [Fact]
    public async Task CropVertical9x16_AndCaption_AndBlurAndZoom_Work()
    {
        var (src, info) = await Source(6);
        var svc = new EditorService();
        var outDir = T.NewDir("edit-out");

        var crop = new EditorState { Sources = { src }, Crop = new CropRect(202, 360, 219, 0) }; // 9:16
        var cropPath = Path.Combine(outDir, "vertical.mp4");
        var r1 = await svc.ExportAsync(crop, new[] { info }, Opt(cropPath));
        Assert.True(r1.Success, r1.Message);
        var ci = T.Info(cropPath);
        _out.WriteLine($"vertical crop: {ci.Width}x{ci.Height}");
        Assert.Equal(202, ci.Width);
        Assert.Equal(360, ci.Height);

        var cap = new EditorState { Sources = { src }, Captions = { new Caption("Nice shot!", 1, 3, 0.5, 0.85, 36) } };
        var capPath = Path.Combine(outDir, "caption.mp4");
        var r2 = await svc.ExportAsync(cap, new[] { info }, Opt(capPath));
        Assert.True(r2.Success, r2.Message);
        Assert.True(T.Dur(capPath) > 5);

        var blur = new EditorState { Sources = { src }, BlurBoxes = { new BlurBox(20, 20, 200, 60, 0, 5) } };
        var blurPath = Path.Combine(outDir, "blur.mp4");
        var r3 = await svc.ExportAsync(blur, new[] { info }, Opt(blurPath));
        Assert.True(r3.Success, r3.Message);
        Assert.True(T.Dur(blurPath) > 5);

        var zoom = new EditorState { Sources = { src }, Zooms = { new ZoomMoment(1, 3, 1.4) } };
        var zoomPath = Path.Combine(outDir, "zoom.mp4");
        var r4 = await svc.ExportAsync(zoom, new[] { info }, Opt(zoomPath));
        Assert.True(r4.Success, r4.Message);
        Assert.True(T.Dur(zoomPath) > 5);
    }

    [Fact]
    public async Task Gif_And_StillPng_Work()
    {
        var (src, info) = await Source(4);
        var svc = new EditorService();
        var dir = T.NewDir("edit-gif");
        var gif = Path.Combine(dir, "clip.gif");
        var g = await svc.ExportGifAsync(new EditorState { Sources = { src } }, new[] { info }, new[] { new MediaRange(0, 0.5, 2.0) }, gif, 320, 12);
        Assert.True(g.Success, g.Message);
        Assert.True(File.Exists(gif) && new FileInfo(gif).Length > 1000);
        var png = Path.Combine(dir, "frame.png");
        var p = await svc.ExportStillAsync(new EditorState { Sources = { src } }, new[] { info }, src, 1.5, png);
        Assert.True(p.Success, p.Message);
        var pi = T.Info(png);
        Assert.Equal(640, pi.Width);
    }

    [Fact]
    public async Task TimelineStrip_And_Waveform_AreGenerated()
    {
        var (src, info) = await Source(6);
        var svc = new EditorService();
        var cache = T.NewDir("edit-tl");
        var strip = await svc.ExtractTimelineAsync(src, 0, info.DurationSeconds, 6, 160, cache);
        Assert.InRange(strip.Count, 4, 6);
        Assert.All(strip, f => Assert.True(File.Exists(f)));
        var wave = await svc.ExtractWaveformAsync(src, cache);
        Assert.NotNull(wave);
        Assert.True(File.Exists(wave!));
    }

    [Fact]
    public void UndoRedo_SnapshotsAreIndependent()
    {
        var s = new EditorState { Sources = { "a.mp4" }, Ranges = { new MediaRange(0, 0, 5) } };
        var clone = s.Clone();
        clone.Ranges[0] = new MediaRange(0, 1, 4);
        clone.Speed = 2;
        Assert.Equal(5, s.Ranges[0].End);
        Assert.Equal(1.0, s.Speed);
        Assert.Equal(4, clone.Ranges[0].End);
        Assert.Equal(2.0, clone.Speed);
    }
}
