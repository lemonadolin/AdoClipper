using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AdoClipper.App;

public sealed class PerformancePage : UserControl, IPage
{
    private readonly TextBlock _ws = Value(), _priv = Value(), _heap = Value(), _buffer = Value(), _ff = Value(), _enc = Value(), _disk = Value(), _fpsNote = Value(), _live = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _advice = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.Bold };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1000) };
    private static TextBlock Value() => new() { FontSize = 22, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.NoWrap };

    public PerformancePage()
    {
        _live.Classes.Add("muted");
        _advice.FontSize = 16;

        Control Stat(string title, TextBlock value, string tip) { var t = Ui.Txt(title, "muted small"); ToolTip.SetTip(t, tip); var c = Ui.Card(Ui.Col(2, t, value), "card2"); c.Margin = new Thickness(0, 0, 10, 10); c.Width = 290; return c; }

        var stats = Ui.Wrap(0, 0,
            Stat("App memory (working set)", _ws, "All memory AdoClipper is using right now, including shared memory. Target: under 150 MB while idle."),
            Stat("Private memory", _priv, "Memory that only AdoClipper uses."),
            Stat(".NET heap", _heap, "Memory used by managed objects. Kept small on purpose."),
            Stat("Clip buffer", _buffer, "Footage kept in the rolling buffer. On disk by default, so it costs no RAM."),
            Stat("FFmpeg processes", _ff, "Background helper programs. Normally 1 while capturing, plus 1 during a save."),
            Stat("Disk free", _disk, "Free space on the clips drive. AdoClipper pauses the buffer when it gets low."),
            Stat("Encoder in use", _enc, "The video encoder that passed a real test encode at startup."));

        var targets = Ui.Card(Ui.Col(6,
            Ui.Txt("Memory targets", "h2"),
            Ui.Txt("These are the numbers AdoClipper aims for. If one is missed, say so — nothing is hidden.", "muted small"),
            Ui.Txt("• Tray, idle, nothing recording: under 150 MB", "small"),
            Ui.Txt("• Clip Mode buffering (5-minute window on disk): adds under 100 MB", "small"),
            Ui.Txt("• Editor open with a 5-minute clip: under 450 MB", "small"),
            Ui.Txt("• Library with 500 clips: under 300 MB (lazy thumbnails)", "small"),
            Ui.Txt("• Two-hour recording: memory grows by no more than 50 MB", "small"),
            Ui.Divider(),
            _live), "card");

        var diagRow = Ui.Wrap(8, 8,
            Ui.Btn("Export diagnostics", "small", () =>
            {
                try { var p = DiagnosticsService.Export(Services.Paths, Services.Settings, Services.Controller.Encoder); Services.Report("Diagnostics saved: " + p, false); }
                catch (Exception ex) { Services.Report("Could not export diagnostics: " + ex.Message, true); }
            }, "Zips the logs and system info."),
            Ui.Btn("Open settings", "ghost small", () => Services.OnNavigate?.Invoke("Settings")),
            Ui.Btn("Self-test", "ghost small", () => Services.OnNavigate?.Invoke("Settings")));
        var pageCol = Ui.Col(12, Ui.Card(Ui.Col(6, _advice, diagRow), "card"), stats, targets);
        pageCol.Margin = new Thickness(0, 0, 6, 14);
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = pageCol,
        };
        _timer.Tick += (_, _) => Sample();
        AttachedToVisualTree += (_, _) => { Sample(); _timer.Start(); };
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }

    private void Sample()
    {
        try
        {
            var c = Services.Controller;
            var s = c.Settings;
            var snap = PerfSampler.Take(Services.Paths.BufferDir, c.Encoder.Name, s.EffectiveClipsFolder);
            _ws.Text = $"{snap.WorkingSetMB:0.0} MB";
            _priv.Text = $"{snap.PrivateMB:0.0} MB";
            _heap.Text = $"{snap.ManagedHeapMB:0.0} MB";
            _buffer.Text = $"{snap.BufferDiskMB:0.0} MB on disk";
            _ff.Text = snap.FfmpegProcesses.ToString();
            _enc.Text = c.Encoder.Name;
            _disk.Text = snap.DiskFreeGB;
            var (advice, level) = PerfSampler.Advice(snap, c.IsRecording, s.Performance.LowImpact);
            _advice.Text = advice;
            _advice.Foreground = level == 0 ? Ui.C("Mint") : level == 1 ? Ui.C("Butter") : Ui.C("Coral");
            _live.Text = $"Right now: {c.Mode} mode · " + (c.Mode == AppMode.Clip
                ? (c.ClipState == CaptureState.Buffering ? $"{snap.BufferDiskMB:0.0} MB in the buffer ({c.BufferSeconds:0} s of footage) · {snap.FfmpegProcesses} FFmpeg process(es)"
                    : c.ClipState == CaptureState.PausedByDisk ? "paused because disk space is low" : "not capturing")
                : (c.IsRecording ? $"recording {MainWindow.FormatElapsed(c.Records.ElapsedSeconds)} · {SizeMath.BytesToMb(c.Records.CurrentBytes()):0.0} MB written" : "not recording"))
                + $". Encoder: {c.Encoder.Name}. Manager threads: {snap.ManagedThreads}.";
            if (c.Encoder.Warning != "") _advice.Text += " " + c.Encoder.Warning;
        }
        catch (Exception ex) { Log.Debug($"Performance sample: {ex.Message}"); }
    }

    public void Refresh() => Sample();
}

public sealed class HelpPage : UserControl
{
    public HelpPage()
    {
        Control Q(string q, string a) => Ui.Card(Ui.Col(4, Ui.Txt(q, "strong"), Ui.Txt(a, "muted")), "card2");
        var s = Services.Controller.Settings;
        var col = Ui.Col(12,
            Ui.Card(Ui.Col(8,
                Ui.Txt("AdoClipper in one minute", "h2"),
                Ui.Txt("Pick Clip Mode or Record Mode at the top of Home. Play your game. Press one key. Done.", ""),
                Ui.Txt($"Your keys: {HotkeyNames.Display(s.Hotkeys.SaveClip)} = save clip · {HotkeyNames.Display(s.Hotkeys.GrabMore)} = grab more after saving · {HotkeyNames.Display(s.Hotkeys.SaveClip2Min)} = save last 2 min · {HotkeyNames.Display(s.Hotkeys.SaveClip5Min)} = save last 5 min · {HotkeyNames.Display(s.Hotkeys.ToggleRecord)} = start/stop recording · {HotkeyNames.Display(s.Hotkeys.Bookmark)} = bookmark.", "muted")), "card"),
            Ui.Card(Ui.Col(8,
                Ui.Txt("Common questions", "h2"),
                Q("What is Clip Mode?", "AdoClipper quietly keeps the last few minutes of play in short files on your disk (not in your RAM). When you press the save key, it joins the last part into one video. It takes about a second when no re-encode is needed."),
                Q("What is Rewind Peek?", "Right after you save, a small card appears in the top-right corner with three frames of where your clip starts. It slides in, stays about three seconds and fades away. It never takes focus or clicks, and on Windows it is hidden from captures so it never shows up in your videos. Press your grab-more key while it is up to extend the clip further back."),
                Q("Why is my clip not full quality?", "The size limit (25 MB by default) keeps files easy to share. AdoClipper lowers the bitrate to fit. If it still does not fit, it lowers the bitrate more, then shortens the clip from the start and tells you. A clip is never saved above the limit."),
                Q("What is the difference between Fast and Precise in the editor?", "Fast copies the video without re-encoding: it is very quick, but cuts snap to the nearest keyframe. Precise re-encodes frame by frame, so cuts are exactly where you put them, but it takes longer."),
                Q("The editor preview has no sound. Is that normal?", "Yes. The preview shows light proxy frames so AdoClipper stays gentle on memory. Sound and captions appear in the exported file."),
                Q("Does AdoClipper touch my game?", "No. It never injects into games, never hooks their rendering, never reads their memory and installs no drivers. It uses the official Windows screen capture, key state and audio APIs. Please still check the rules of competitive games about recording and clips."),
                Q("Where are my files?", $"Clips: {s.EffectiveClipsFolder}. Settings and logs: {Services.Paths.DataDir}. Nothing leaves your PC: no accounts, no telemetry, no uploads, no ads."),
                Q("Which encoder is used on my Intel Arc card?", "AdoClipper tries Intel Quick Sync first, then NVIDIA, then AMD, then software. At startup it runs a tiny real test encode. If only software works, it says so here and on the Performance page."),
                Q("How do I get help?", "Open Settings, expand Advanced and press \"Export diagnostics\". It zips the logs and system info into one file you can send.")), "card"),
            Ui.Card(Ui.Col(6,
                Ui.Txt("Testing honesty", "h3"),
                Ui.Txt("Capture, sound, global hotkeys and the Rewind Peek exclusion were only tested inside a Linux sandbox with synthetic video. They still need a check on real Windows. See REAL-PC-CHECKLIST.md and TEST_REPORT.md next to the app.", "muted")), "card"));
        col.Margin = new Thickness(0, 0, 6, 14);
        Content = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = col };
    }
}
