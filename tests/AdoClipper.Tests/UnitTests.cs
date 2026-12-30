using AdoClipper.Core;

namespace AdoClipper.Tests;

public class SizeMathTests
{
    [Fact]
    public void OneMb_IsOneMillionBytes()
    {
        Assert.Equal(1_000_000, SizeMath.BytesPerMB);
        Assert.Equal(25_000_000, SizeMath.MbToBytes(25));
        Assert.Equal(25.0, SizeMath.BytesToMb(25_000_000), 3);
    }

    [Theory]
    [InlineData(25, 30, 6300, 6500)]
    [InlineData(25, 60, 3100, 3300)]
    [InlineData(25, 300, 600, 680)]
    public void TotalBitrate_MatchesSpecExamples(double mb, double seconds, int lowKbps, int highKbps)
    {
        var total = SizeMath.TargetTotalKbps(SizeMath.MbToBytes(mb), seconds);
        Assert.InRange(total, lowKbps, highKbps);
    }

    [Fact]
    public void VideoBitrate_IsTotalMinusAudio_WithFivePercentMargin()
    {
        long limit = SizeMath.MbToBytes(25);
        int total = SizeMath.TargetTotalKbps(limit, 30);
        int video = SizeMath.VideoKbps(limit, 30, 128);
        Assert.Equal(total - 128, video);
        // total * 30 s / 8 must stay under the limit
        Assert.True(total * 1000.0 * 30.0 / 8.0 <= limit);
    }

    [Fact]
    public void Plan_25Mb_30s_Balanced_IsAbout720p60_Good()
    {
        var p = SizeMath.Plan(SizeMath.MbToBytes(25), 30, QualityPriority.Balanced, 1920, 1080, 60);
        Assert.Equal(1280, p.Width);
        Assert.Equal(720, p.Height);
        Assert.Equal(60, p.Fps);
        Assert.Equal("Good", p.Rating);
        Assert.Contains("720p60", SizeMath.Describe(p));
        Assert.Contains("Good", SizeMath.Describe(p));
    }

    [Fact]
    public void Plan_RespectsPriority()
    {
        var sharp = SizeMath.Plan(SizeMath.MbToBytes(25), 60, QualityPriority.Sharpness, 1920, 1080, 60);
        var smooth = SizeMath.Plan(SizeMath.MbToBytes(25), 60, QualityPriority.Smoothness, 1920, 1080, 60);
        Assert.True(smooth.Width * smooth.Height * smooth.Fps < sharp.Width * sharp.Height * sharp.Fps);
    }

    [Fact]
    public void Plan_NeverUpscalesPastSource_AndNeverGoesBlurrySilently()
    {
        var small = SizeMath.Plan(SizeMath.MbToBytes(100), 10, QualityPriority.Balanced, 854, 480, 30);
        Assert.True(small.Width <= 854);
        var tiny = SizeMath.Plan(SizeMath.MbToBytes(5), 300, QualityPriority.Balanced, 1920, 1080, 60);
        Assert.Equal("Blurry", tiny.Rating);
        Assert.True(tiny.Height <= 360);
    }

    [Fact]
    public void RatingThresholds()
    {
        Assert.Equal(QualityRating.Great, SizeMath.Rate(0.2));
        Assert.Equal(QualityRating.Good, SizeMath.Rate(0.1));
        Assert.Equal(QualityRating.Okay, SizeMath.Rate(0.05));
        Assert.Equal(QualityRating.Blurry, SizeMath.Rate(0.01));
    }
}

public class NamingTests
{
    [Theory]
    [InlineData("a:b*c?d\"e<f>g|h", "a_b_c_d_e_f_g_h")]
    [InlineData("  trail.  ", "trail")]
    [InlineData("", "clip")]
    [InlineData("..", "clip")]
    public void Sanitize_RemovesCharactersWindowsForbids(string input, string expected)
    {
        Assert.Equal(expected, Naming.SanitizeFileName(input));
    }

    [Fact]
    public void Sanitize_HandlesReservedNames()
    {
        Assert.Equal("_CON", Naming.SanitizeFileName("CON"));
        Assert.Equal("_nul.txt", Naming.SanitizeFileName("nul.txt"));
    }

    [Fact]
    public void Template_ReplacesGameDateTimeDuration()
    {
        var when = new DateTime(2026, 12, 30, 21, 5, 9);
        var name = Naming.BuildFileName("{game}_{date}_{time}_{duration}", "Valorant: Ranked", when, 90, ".mp4");
        Assert.Equal("Valorant_ Ranked_2026-12-30_21-05-09_1m30s.mp4", name);
        Assert.EndsWith(".mp4", name);
        Assert.DoesNotContain(":", name);
    }

    [Fact]
    public void UniquePath_NeverOverwrites()
    {
        var dir = T.NewDir("naming");
        var first = Naming.UniquePath(dir, "clip.mp4");
        File.WriteAllText(first, "a");
        var second = Naming.UniquePath(dir, "clip.mp4");
        Assert.NotEqual(first, second);
        Assert.Equal("clip (2).mp4", Path.GetFileName(second));
        File.WriteAllText(second, "b");
        Assert.Equal("clip (3).mp4", Path.GetFileName(Naming.UniquePath(dir, "clip.mp4")));
    }

    [Fact]
    public void FolderFallback_WhenRequestedFolderIsAFile()
    {
        var dir = T.NewDir("fallback");
        var blocker = Path.Combine(dir, "notafolder");
        File.WriteAllText(blocker, "x");
        var (folder, warning) = Naming.ResolveFolder(Path.Combine(blocker, "clips"), SubfolderMode.None, "Game", DateTime.Now);
        Assert.NotNull(warning);
        Assert.True(Directory.Exists(folder));
        Assert.NotEqual(Path.Combine(blocker, "clips"), folder);
    }

    [Fact]
    public void Duration_Format()
    {
        Assert.Equal("30s", Naming.FormatDuration(30));
        Assert.Equal("2m00s", Naming.FormatDuration(120));
        Assert.Equal("1h01m", Naming.FormatDuration(3660));
    }
}

public class SettingsTests
{
    [Fact]
    public void Defaults_MatchSpec()
    {
        var s = new AppSettings().Normalize();
        Assert.Equal("F8", s.Hotkeys.SaveClip);
        Assert.Equal("F9", s.Hotkeys.GrabMore);
        Assert.Equal("F10", s.Hotkeys.SaveClip2Min);
        Assert.Equal("F11", s.Hotkeys.SaveClip5Min);
        Assert.Equal("F7", s.Hotkeys.ToggleRecord);
        Assert.Equal("F6", s.Hotkeys.Bookmark);
        Assert.Equal("", s.Hotkeys.Screenshot);
        Assert.Equal("", s.Hotkeys.MuteMic);
        Assert.True(s.Clip.SizeLimitEnabled);
        Assert.Equal(25, s.Clip.SizeLimitMB);
        Assert.Equal(30, s.Clip.SaveDurationSeconds);
        Assert.True(s.Clip.BufferOnDisk);
        Assert.False(s.Record.SizeLimitEnabled);
        Assert.Equal(RecordLimitStrategy.Split, s.Record.LimitStrategy);
        Assert.False(s.AutoDeleteOldClips);
        Assert.Equal(512, s.Clip.RamBufferCapMB);
        Assert.Equal(330, s.ClipWindowSeconds);
    }

    [Fact]
    public void SaveLoad_RoundTrip_IsAtomic()
    {
        var dir = T.NewDir("settings");
        var store = new SettingsStore(Path.Combine(dir, "settings.json"));
        var s = store.Load();
        s.ClipsFolder = Path.Combine(dir, "clips");
        s.Clip.SizeLimitMB = 10;
        s.Hotkeys.SaveClip = "F4";
        s.Clip.Priority = QualityPriority.Sharpness;
        store.Save(s);
        Assert.True(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
        var back = new SettingsStore(store.FilePath).Load();
        Assert.Equal(10, back.Clip.SizeLimitMB);
        Assert.Equal("F4", back.Hotkeys.SaveClip);
        Assert.Equal(QualityPriority.Sharpness, back.Clip.Priority);
    }

    [Fact]
    public void CorruptFile_FallsBackToDefaults_AndKeepsBrokenCopy()
    {
        var dir = T.NewDir("settings-bad");
        var file = Path.Combine(dir, "settings.json");
        File.WriteAllText(file, "{ this is not json !! ");
        var store = new SettingsStore(file);
        var s = store.Load();
        Assert.True(store.LastLoadWasRecovered);
        Assert.Equal("F8", s.Hotkeys.SaveClip);
        Assert.True(File.Exists(file + ".broken"));
    }

    [Fact]
    public void Normalize_ClampsDangerousValues()
    {
        var s = new AppSettings();
        s.Clip.RamBufferCapMB = 99999;
        s.Clip.SaveDurationSeconds = 9999;
        s.Clip.SizeLimitMB = -5;
        s.Clip.SegmentSeconds = 0;
        s.Clip.MaxClipSeconds = 100000;
        s.Performance.FfmpegThreads = 100;
        s.Record.Fps = 500;
        s.Normalize();
        Assert.Equal(2048, s.Clip.RamBufferCapMB);
        Assert.Equal(300, s.Clip.SaveDurationSeconds);
        Assert.Equal(25, s.Clip.SizeLimitMB);
        Assert.Equal(1, s.Clip.SegmentSeconds);
        Assert.Equal(300, s.Clip.MaxClipSeconds);
        Assert.Equal(16, s.Performance.FfmpegThreads);
        Assert.Equal(60, s.Record.Fps);
    }

    [Fact]
    public void ClipWindow_CoversLongestSavePlusGrabHistory()
    {
        var s = new AppSettings();
        s.Clip.SaveDurationSeconds = 30;
        s.Clip.ExtraHistorySeconds = 30;
        Assert.Equal(330, s.ClipWindowSeconds);
        s.Clip.ExtraHistorySeconds = 5000;
        Assert.Equal(360, s.ClipWindowSeconds);
    }
}

public class HotkeyTests
{
    [Theory]
    [InlineData("F8", 0x77)]
    [InlineData("F7", 0x76)]
    [InlineData("F1", 0x70)]
    [InlineData("Space", 0x20)]
    [InlineData("Up", 0x26)]
    [InlineData("NumPad5", 0x65)]
    [InlineData("A", 0x41)]
    [InlineData("XButton1", 0x05)]
    [InlineData("XButton2", 0x06)]
    public void Names_MapToVirtualKeys(string name, int vk)
    {
        Assert.True(HotkeyNames.IsValid(name));
        Assert.Equal(vk, HotkeyNames.ToVk(name));
    }

    [Fact]
    public void InvalidNames_AreNotBound()
    {
        Assert.False(HotkeyNames.IsValid("NotAKey"));
        Assert.Null(HotkeyNames.ToVk(""));
        Assert.Equal("Not set", HotkeyNames.Display(""));
    }

    [Fact]
    public void RiskyGameKeys_AreDetectedButAllowed()
    {
        foreach (var k in new[] { "W", "A", "S", "D", "Space", "Up", "Tab" }) Assert.True(HotkeyNames.IsRiskyInGames(k));
        Assert.False(HotkeyNames.IsRiskyInGames("F8"));
    }

    [Fact]
    public void HoldingAKey_FiresOnlyOnce()
    {
        using var svc = new HotkeyService();
        svc.Configure(new HotkeySettings());
        int fired = 0;
        svc.Pressed += a => { if (a == HotkeyAction.SaveClip) fired++; };
        var down = new HashSet<int> { 0x77 };
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 10; i++) { svc.PollStep(vk => down.Contains(vk), t.AddMilliseconds(i * 30)); }
        Assert.Equal(1, fired);
        // Release and press again later: fires again.
        down.Clear();
        svc.PollStep(vk => down.Contains(vk), t.AddSeconds(1));
        down.Add(0x77);
        svc.PollStep(vk => down.Contains(vk), t.AddSeconds(1.1));
        Assert.Equal(2, fired);
    }

    [Fact]
    public void SeveralSaveKeys_HaveOwnDurations()
    {
        using var svc = new HotkeyService();
        svc.Configure(new HotkeySettings());
        var fired = new List<HotkeyAction>();
        svc.Pressed += a => fired.Add(a);
        svc.PollStep(vk => vk == 0x77); // F8
        svc.PollStep(vk => false);
        svc.PollStep(vk => vk == 0x79); // F10
        svc.PollStep(vk => false);
        svc.PollStep(vk => vk == 0x7A); // F11
        Assert.Equal(new[] { HotkeyAction.SaveClip, HotkeyAction.SaveClip2Min, HotkeyAction.SaveClip5Min }, fired);
    }
}

public class LibraryUnitTests
{
    [Fact]
    public void Filter_ByKind_Search_Favorite_Sort()
    {
        var items = new List<ClipItem>
        {
            new() { Path = "a.mp4", Kind = "clip", Game = "Valorant", DurationSeconds = 30, ModifiedUtc = new DateTime(2026, 1, 1), SizeBytes = 5_000_000 },
            new() { Path = "b.mp4", Kind = "recording", Game = "Minecraft", DurationSeconds = 300, ModifiedUtc = new DateTime(2026, 1, 2), SizeBytes = 50_000_000, Favorite = true },
            new() { Path = "c.mp4", Kind = "clip", Game = "Minecraft", DurationSeconds = 60, ModifiedUtc = new DateTime(2026, 1, 3), SizeBytes = 9_000_000, Tags = new() { "funny" } },
        };
        Assert.Equal(2, LibraryService.ApplyFilter(items, null, "clip", "newest", false).Count);
        Assert.Single(LibraryService.ApplyFilter(items, "funny", "all", "newest", false));
        Assert.Equal("c.mp4", LibraryService.ApplyFilter(items, "minecraft", "all", "newest", false)[0].Path);
        Assert.Single(LibraryService.ApplyFilter(items, null, "all", "newest", true));
        Assert.Equal("b.mp4", LibraryService.ApplyFilter(items, null, "all", "largest", false)[0].Path);
        Assert.Equal("c.mp4", LibraryService.ApplyFilter(items, null, "all", "newest", false)[0].Path);
    }

    [Fact]
    public void Scan_ReadsSidecars_AndSkipsMissingFiles()
    {
        var dir = T.NewDir("libscan");
        var p = Path.Combine(dir, "clip_x.mp4");
        File.WriteAllText(p, "not a real video but a file");
        ClipMeta.Write(p, new ClipMetadata { Game = "TestGame", DurationSeconds = 42, Favorite = true, Tags = new() { "t1" }, Kind = "clip" });
        var items = LibraryService.Scan(new[] { dir });
        Assert.Single(items);
        Assert.Equal("TestGame", items[0].Game);
        Assert.Equal(42, items[0].DurationSeconds);
        Assert.True(items[0].Favorite);
        File.Delete(p);
        Assert.Empty(LibraryService.Scan(new[] { dir }));
    }
}
