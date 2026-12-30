using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AdoClipper.App;

public sealed class SettingsPage : UserControl, IPage
{
    private readonly MainWindow _main;
    private readonly TextBlock _preview = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _preview2 = new() { TextWrapping = TextWrapping.Wrap };
    private HotkeyAction? _listening;
    private Button? _listeningButton;
    private readonly Dictionary<HotkeyAction, Button> _hotkeyButtons = new();
    private bool _loading = true;

    public SettingsPage(MainWindow main)
    {
        _main = main;
        _preview.FontWeight = FontWeight.Bold;
        _preview2.Classes.Add("muted");

        var root = Ui.Col(14,
            BuildFolders(), BuildClip(), BuildRecord(), BuildHotkeys(), BuildPerformance(), BuildAppearance(), BuildAdvanced());
        root.Margin = new Thickness(0, 0, 6, 14);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        _loading = false;
        UpdatePreview();
        AddHandler(KeyDownEvent, OnCaptureKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnCaptureMouse, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private AppSettings S => Services.Controller.Settings;
    private void Save() { if (!_loading) Services.Controller.ApplySettings(S); UpdatePreview(); }

    private void UpdatePreview()
    {
        var s = S;
        if (s.Clip.SizeLimitEnabled)
        {
            var plan = SizeMath.Plan(SizeMath.MbToBytes(s.Clip.SizeLimitMB), s.Clip.SaveDurationSeconds, s.Clip.Priority, 1920, 1080, 60);
            _preview.Text = $"{s.Clip.SaveDurationSeconds} s at {s.Clip.SizeLimitMB:0.#} MB → about {plan.Height}p{plan.Fps}, {plan.Rating}";
            _preview2.Text = $"That is {plan.VideoKbps} kbps for video plus {plan.AudioKbps} kbps for sound. Ratings: Great, Good, Okay, Blurry. If the limit is still exceeded, AdoClipper tries lower bitrates, then shortens the clip from the start and tells you.";
        }
        else
        {
            _preview.Text = $"No size limit: clips keep full quality ({s.Clip.SaveDurationSeconds} s).";
            _preview2.Text = "The buffer is then capped only by the storage limit below.";
        }
    }

    // ---------- Controls ----------

    private Control Row(string label, Control control, string? tip = null)
    {
        var l = Ui.Txt(label, "muted");
        l.VerticalAlignment = VerticalAlignment.Center;
        l.MinWidth = 190;
        if (tip != null) { ToolTip.SetTip(l, tip); ToolTip.SetTip(control, tip); }
        var row = Ui.Row(10, l, control);
        row.Margin = new Thickness(0, 2);
        return row;
    }

    private CheckBox Check(string label, bool value, Action<bool> set, string? tip = null)
    {
        var cb = new CheckBox { Content = label, IsChecked = value };
        cb.IsCheckedChanged += (_, _) => { if (!_loading) { set(cb.IsChecked == true); Save(); } };
        if (tip != null) ToolTip.SetTip(cb, tip);
        return cb;
    }

    private TextBox Num(string value, Action<double> set, double min, double max, double width = 90)
    {
        var tb = new TextBox { Text = value, Width = width };
        void Commit()
        {
            if (_loading) return;
            if (!double.TryParse(tb.Text?.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) { tb.Text = value; return; }
            v = Math.Clamp(v, min, max);
            set(v);
            tb.Text = v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            Save();
        }
        tb.LostFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        return tb;
    }

    private ComboBox Combo(IEnumerable<string> items, int selected, Action<int> set, double width = 220)
    {
        var cb = new ComboBox { ItemsSource = items.ToList(), SelectedIndex = selected, Width = width };
        cb.SelectionChanged += (_, _) => { if (!_loading && cb.SelectedIndex >= 0) { set(cb.SelectedIndex); Save(); } };
        return cb;
    }

    private Control Section(string title, string subtitle, params Control[] children)
        => Ui.Card(Ui.Col(8, Ui.Txt(title, "h2"), Ui.Txt(subtitle, "muted small"), Ui.Divider(), Ui.Col(6, children)), "card");

    // ---------- Sections ----------

    private Control BuildFolders()
    {
        var s = S;
        var clipsBox = new TextBox { Text = s.ClipsFolder, Width = 420 };
        clipsBox.LostFocus += (_, _) => { if (!_loading) { s.ClipsFolder = string.IsNullOrWhiteSpace(clipsBox.Text) ? AppPaths.DefaultClipsFolder : clipsBox.Text!.Trim(); Save(); } };
        var browse = Ui.Btn("Browse…", "small", async () =>
        {
            var top = TopLevel.GetTopLevel(this);
            var folders = top == null ? null : await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose where clips are saved", AllowMultiple = false });
            var path = folders?.FirstOrDefault()?.TryGetLocalPath();
            if (path != null) { s.ClipsFolder = path; clipsBox.Text = path; if (s.RecordingsFolder == AppPaths.DefaultClipsFolder) s.RecordingsFolder = path; Save(); }
        }, "Pick your save folder");

        var recBox = new TextBox { Text = s.RecordingsFolder, Width = 420 };
        recBox.LostFocus += (_, _) => { if (!_loading) { s.RecordingsFolder = string.IsNullOrWhiteSpace(recBox.Text) ? s.ClipsFolder : recBox.Text!.Trim(); Save(); } };
        var template = new TextBox { Text = s.FileNameTemplate, Width = 420 };
        template.LostFocus += (_, _) => { if (!_loading) { s.FileNameTemplate = template.Text ?? ""; Save(); } };

        return Section("Saving, folders and names", "Where clips go and what they are called.",
            Row("Clips folder", Ui.Row(8, clipsBox, browse), "New clips are saved here. If the folder is missing or full, AdoClipper uses your Videos\\AdoClipper folder and warns you."),
            Row("Recordings folder", recBox, "Record Mode saves here. Empty means the same folder as clips."),
            Row("Subfolders", Combo(new[] { "No subfolders", "One folder per month", "One folder per game" }, (int)s.Subfolders, i => s.Subfolders = (SubfolderMode)i), "Optional automatic folders."),
            Row("File name", template, "Use {game}, {date}, {time} and {duration}. Characters Windows does not allow are removed automatically. Existing files are never overwritten."),
            Row("Storage cap", Ui.Row(8,
                Check("Delete oldest non-favorite clips above", s.AutoDeleteOldClips, v => s.AutoDeleteOldClips = v, "Off by default. Only files AdoClipper created are ever deleted."),
                Num(s.StorageCapGB.ToString("0.#"), v => s.StorageCapGB = v, 0, 100000), Ui.Txt("GB", "muted small")), "Optional: keeps your clips folder from growing forever."),
            Check("Send deleted files to the Recycle Bin", s.RecycleDeletedFiles, v => s.RecycleDeletedFiles = v, "So a mistake is always undoable (Windows)."));
    }

    private Control BuildClip()
    {
        var s = S.Clip;
        var dur = new Slider { Minimum = 5, Maximum = 300, Value = s.SaveDurationSeconds, Width = 300, TickFrequency = 5, IsSnapToTickEnabled = true };
        var durText = Ui.Txt($"{s.SaveDurationSeconds} s", "strong");
        dur.ValueChanged += (_, _) => { if (_loading) return; s.SaveDurationSeconds = (int)Math.Round(dur.Value); durText.Text = $"{s.SaveDurationSeconds} s"; Save(); };
        var presets = Ui.Row(6, new[] { 30, 60, 120, 180, 300 }.Select(sec => Ui.Btn(Naming.FormatDuration(sec).Replace("00s", ""), "small", () => { dur.Value = sec; })).ToArray());

        var limitCheck = Check("Limit clip file size", s.SizeLimitEnabled, v => s.SizeLimitEnabled = v, "On by default: 25 MB. 1 MB = 1,000,000 bytes. A saved clip is never bigger than the limit.");
        var limitBox = Num(s.SizeLimitMB.ToString("0.##"), v => s.SizeLimitMB = v, 1, 10000);
        var limitPresets = Ui.Wrap(6, 6, new[] { ("Discord", 10.0), ("25 MB", 25.0), ("50 MB", 50.0), ("100 MB", 100.0) }.Select(p => (Control)Ui.Btn(p.Item1, "ghost small", () => { limitBox.Text = p.Item2.ToString("0.#"); s.SizeLimitMB = p.Item2; Save(); }))
            .Append((Control)Ui.Btn("Full quality (limit off)", "ghost small", () => { limitCheck.IsChecked = false; s.SizeLimitEnabled = false; Save(); })).ToArray());

        var bufferMode = Combo(new[] { "On disk (recommended: light on RAM)", "In RAM (faster save, uses memory)" }, s.BufferOnDisk ? 0 : 1, i => { s.BufferOnDisk = i == 0; Save(); }, 360);
        return Section("Clip Mode", "How long a clip is, and how big it may be.",
            Ui.Txt("Save length (last 30 seconds by default):", "muted small"), Ui.Row(10, dur, durText), presets,
            Ui.Txt("Save keys for fixed lengths: F8 = your chosen length, F10 = 2 minutes, F11 = 5 minutes. Maximum is 5 minutes.", "muted small"),
            Ui.Divider(),
            Row("Size limit", Ui.Row(8, limitCheck, limitBox, Ui.Txt("MB", "muted small")), "Target bitrate = (limit × 8 × 0.95 ÷ seconds) − audio. After encoding the real size is measured."),
            limitPresets,
            Ui.Card(Ui.Col(2, _preview, _preview2), "card2"),
            Row("Quality priority", Combo(new[] { "Balanced", "Sharpness (lower FPS)", "Smoothness (lower resolution)" }, (int)s.Priority, i => s.Priority = (QualityPriority)i), "What to keep when the bitrate is tight."),
            Row("Buffer storage", bufferMode, "Disk by default: the rolling buffer lives in files, not in your RAM. RAM mode is capped."),
            Row("RAM buffer cap", Ui.Row(8, Num(s.RamBufferCapMB.ToString(), v => s.RamBufferCapMB = (int)v, 64, 2048), Ui.Txt("MB (max 2048)", "muted small")), "Only used when buffer storage is set to RAM."),
            Row("Segment length", Ui.Row(8, Num(s.SegmentSeconds.ToString(), v => s.SegmentSeconds = (int)v, 1, 10), Ui.Txt("seconds", "muted small")), "Short segments save faster. About 2 seconds is a good balance."),
            Row("Grab more history", Ui.Row(8, Num(s.ExtraHistorySeconds.ToString(), v => s.ExtraHistorySeconds = (int)v, 0, 60), Ui.Txt("extra seconds kept in the buffer", "muted small")), "Extra footage kept so F9 can reach further back."),
            Check("Also keep a full-quality copy (clearly marked as not size-limited)", s.KeepFullQualityCopy, v => s.KeepFullQualityCopy = v, "When the size limit forces a re-encode, the original quality copy is saved too."));
    }

    private Control BuildRecord()
    {
        var s = S.Record;
        var mic = new TextBox { Text = s.MicrophoneDevice, Width = 260, Watermark = "Microphone device name (optional)" };
        mic.LostFocus += (_, _) => { if (!_loading) { s.MicrophoneDevice = mic.Text ?? ""; Save(); } };
        var loop = new TextBox { Text = s.LoopbackDevice, Width = 260, Watermark = "System sound device (optional)" };
        loop.LostFocus += (_, _) => { if (!_loading) { s.LoopbackDevice = loop.Text ?? ""; Save(); } };
        var region = new TextBox { Text = s.Region, Width = 160 };
        region.LostFocus += (_, _) => { if (!_loading) { s.Region = region.Text ?? "0,0,1280,720"; Save(); } };
        var windowTitle = new TextBox { Text = s.WindowTitle, Width = 260, Watermark = "Exact window title" };
        windowTitle.LostFocus += (_, _) => { if (!_loading) { s.WindowTitle = windowTitle.Text ?? ""; Save(); } };
        var fps = Combo(new[] { "15 fps", "24 fps", "30 fps", "60 fps" }, s.Fps switch { 15 => 0, 24 => 1, 60 => 3, _ => 2 }, i => s.Fps = new[] { 15, 24, 30, 60 }[i]);
        return Section("Record Mode", "Full recordings from Start to Stop.",
            Row("Size limit", Ui.Row(8, Check("Limit recording size", s.SizeLimitEnabled, v => s.SizeLimitEnabled = v, "Off by default: a long video squeezed into 25 MB looks terrible."), Num(s.SizeLimitMB.ToString("0.##"), v => s.SizeLimitMB = v, 1, 100000), Ui.Txt("MB", "muted small"))),
            Row("When the limit is reached", Combo(new[] { "Split into parts under the limit", "Stop recording safely", "Compress after stopping to fit one file" }, (int)s.LimitStrategy, i => s.LimitStrategy = (RecordLimitStrategy)i), "Split is the default. Compress shows the expected quality in the Performance page and here."),
            Row("Countdown before recording", Ui.Row(8, Num(s.CountdownSeconds.ToString(), v => s.CountdownSeconds = (int)v, 0, 10), Ui.Txt("seconds (0 = off)", "muted small"))),
            Row("Capture", Combo(new[] { "Full screen", "Region", "One window" }, s.CaptureTarget switch { "Region" => 1, "Window" => 2, _ => 0 }, i => s.CaptureTarget = new[] { "FullScreen", "Region", "Window" }[i]), "What part of the screen is captured."),
            Row("Region (x,y,width,height)", region, "Used when Capture is set to Region."),
            Row("Window title", windowTitle, "Used when Capture is set to One window. Enter the exact title."),
            Row("Frame rate", fps),
            Check("Record system sound", s.RecordSystemAudio, v => s.RecordSystemAudio = v, "Plays back what your game and PC sound like. On Windows this needs a loopback device (see below)."),
            Row("System sound device", loop, "Windows only: name of a loopback capture device (for example Stereo Mix or virtual-audio-capturer). Leave empty to skip system sound."),
            Check("Record microphone", s.RecordMicrophone, v => s.RecordMicrophone = v, "The microphone is easy to switch off with its hotkey or here."),
            Row("Microphone device", mic, "Windows only: name of your microphone as shown in Windows sound settings."),
            Check("Show mouse cursor", s.ShowCursor, v => s.ShowCursor = v),
            Check("Keep the Clip buffer on while recording (\"Both\")", s.BothMode, v => s.BothMode = v, "Then you can still save short clips from inside a long recording."));
    }

    private Control BuildHotkeys()
    {
        var h = S.Hotkeys;
        var grid = Ui.Col(4);
        void Add(HotkeyAction a, string label, Func<string> get, Action<string> set, string? tip = null)
        {
            var btn = new Button { Content = HotkeyNames.Display(get()), Width = 140, Classes = { "small" }, HorizontalContentAlignment = HorizontalAlignment.Center };
            btn.Click += (_, _) =>
            {
                _listening = a; _listeningButton = btn;
                btn.Content = "Press a key…";
                Services.Main?.ShowToast("Press any single key or mouse side button now. Press Escape to cancel.", false, 5);
            };
            _hotkeyButtons[a] = btn;
            grid.Children.Add(Row(label, Ui.Row(8, btn, Ui.Btn("Clear", "ghost small", () => { set(""); btn.Content = "Not set"; Save(); })), tip));
        }
        Add(HotkeyAction.SaveClip, "Save clip (chosen length)", () => h.SaveClip, v => h.SaveClip = v, "Default F8. Saves the last 30 seconds (or the length you picked).");
        Add(HotkeyAction.GrabMore, "Grab more (while Rewind Peek is up)", () => h.GrabMore, v => h.GrabMore = v, "Default F9. Extends the clip further back, up to 5 minutes.");
        Add(HotkeyAction.SaveClip2Min, "Save last 2 minutes", () => h.SaveClip2Min, v => h.SaveClip2Min = v, "Default F10.");
        Add(HotkeyAction.SaveClip5Min, "Save last 5 minutes", () => h.SaveClip5Min, v => h.SaveClip5Min = v, "Default F11.");
        Add(HotkeyAction.ToggleRecord, "Start / stop recording", () => h.ToggleRecord, v => h.ToggleRecord = v, "Default F7.");
        Add(HotkeyAction.Bookmark, "Bookmark (while recording)", () => h.Bookmark, v => h.Bookmark = v, "Default F6.");
        Add(HotkeyAction.Screenshot, "Screenshot (PNG)", () => h.Screenshot, v => h.Screenshot = v, "Not set by default.");
        Add(HotkeyAction.MuteMic, "Mute / unmute microphone", () => h.MuteMic, v => h.MuteMic = v, "Not set by default.");

        return Section("Hotkeys", "Click a key box, then press the key you want. Any single key works, F-keys, arrows, numpad keys and mouse side buttons.",
            grid,
            Ui.Txt("Keys are watched with the official Windows key state API. No hooks, no game memory, no injection. If a game runs as administrator, AdoClipper needs to run as administrator too so it can still see your keys.", "muted small"));
    }

    private Control BuildPerformance()
    {
        var s = S.Performance;
        return Section("Performance and memory", "AdoClipper is built to be the lightest thing on your PC while you play.",
            Check("Low-impact mode (lower FPS, shorter buffer, no thumbnails, no animations)", s.LowImpact, v => s.LowImpact = v, "One switch that turns down the extra work."),
            Row("Helper job threads", Ui.Row(8, Num(s.FfmpegThreads.ToString(), v => s.FfmpegThreads = (int)v, 1, 16), Ui.Txt("threads for background encoding", "muted small")), "Capped at 2 by default so your game keeps its cores."),
            Row("Clip capture FPS", Ui.Row(8, Num(s.ClipFps.ToString(), v => s.ClipFps = (int)v, 10, 60), Ui.Txt("frames per second", "muted small"))),
            Check("Run helper jobs at below-normal priority", s.BelowNormalPriority, v => s.BelowNormalPriority = v),
            Row("Pause Clip Mode when free disk space is under", Ui.Row(8, Num(s.MinFreeDiskGB.ToString("0.##"), v => s.MinFreeDiskGB = v, 0.1, 1000), Ui.Txt("GB", "muted small")), "AdoClipper pauses the buffer instead of filling your disk."),
            Row("Thumbnail cache cap", Ui.Row(8, Num(s.ThumbnailCapMB.ToString(), v => s.ThumbnailCapMB = (int)v, 10, 5000), Ui.Txt("MB", "muted small")), "Oldest thumbnails are removed when the cache is full. Default 200 MB."),
            Check("Thumbnails only for clips you can see", s.LazyThumbnails, v => s.LazyThumbnails = v));
    }

    private Control BuildAppearance()
    {
        var a = S.Appearance;
        return Section("Look and feel", "Make AdoClipper yours.",
            Row("Theme", Combo(new[] { "Plum Night (dark)", "Strawberry Milk (light)" }, a.Theme == "StrawberryMilk" ? 1 : 0, async i =>
            {
                a.Theme = i == 0 ? "PlumNight" : "StrawberryMilk";
                var s = Services.Controller.Settings;
                s.Appearance.Theme = a.Theme;
                Services.Controller.ApplySettings(s);
                Pal.Apply(Application.Current!, a.Theme);
                await Task.Delay(60);
                _main.Navigate("Settings");
            })),
            Check("Animations", a.Animations, v => a.Animations = v, "Page slides, button squish and the save celebration. Turn off for zero animation work."),
            Check("Show Ado the mascot", a.AdoEnabled, v => a.AdoEnabled = v),
            Check("Let Ado breathe while idle (off by default to save CPU)", a.AdoIdleBreathing, v => a.AdoIdleBreathing = v),
            Check("Play a short sound when a clip is saved", S.SaveSound, v => S.SaveSound = v),
            Check("Show a small confirmation after saving", S.SaveToast, v => S.SaveToast = v),
            Check("Show the Rewind Peek card after saving", S.RewindPeekEnabled, v => S.RewindPeekEnabled = v, "It is always hidden from captures on Windows. If that is not possible, it stays off and you get a sound instead."));
    }

    private Control BuildAdvanced()
    {
        var body = Ui.Col(8,
            Row("Encoder", Combo(new[] { "Automatic (Quick Sync first)", "Intel Quick Sync", "NVIDIA NVENC", "AMD AMF", "Software (libx264)" }, S.Encoder switch { "qsv" => 1, "nvenc" => 2, "amf" => 3, "libx264" => 4, _ => 0 }, async i =>
            {
                S.Encoder = new[] { "auto", "qsv", "nvenc", "amf", "libx264" }[i];
                Save();
                Services.Report("Checking encoders again…", false);
                await Services.Controller.InitializeAsync();
                Services.Report($"Encoder in use: {Services.Controller.Encoder.Name}", false);
            }, 280), "AdoClipper runs a tiny real test encode at startup. Hardware encoders (Quick Sync) come first; software is only used with a clear warning."),
            Ui.Card(Ui.Col(4,
                Ui.Txt("Encoder check results", "strong"),
                Ui.Col(2, Services.Controller.Encoder.Checks.Select(c => (Control)Ui.Txt($"{(c.Works ? "OK" : "Not available")} · {c.Name}" + (c.Works ? "" : $" — {c.Detail}"), c.Works ? "mint small" : "muted small")).ToArray()),
                Services.Controller.Encoder.Warning != "" ? Ui.Txt(Services.Controller.Encoder.Warning, "coral small") : Ui.Txt($"Using: {Services.Controller.Encoder.Name}", "mint small")), "card2"),
            Row("Rewind Peek position", Ui.Txt("Top right corner, about 20% of screen width. Shows 3 frames from the clip start.", "muted small")),
            Ui.Row(8,
                Ui.Btn("Run the self-test", "primary small", async () => { var report = await SelfTest.RunAsync(); Services.Main?.ShowToast(report.Summary, !report.AllOk, 8); await ShowReportAsync(report); }),
                Ui.Btn("Export diagnostics", "small", () =>
                {
                    try { var p = DiagnosticsService.Export(Services.Paths, S, Services.Controller.Encoder); Services.Report("Diagnostics saved: " + p, false); }
                    catch (Exception ex) { Services.Report("Could not export diagnostics: " + ex.Message, true); }
                }, "Zips the logs and system info so you can send them for help."),
                Ui.Btn("Open data folder", "ghost small", () =>
                {
                    try
                    {
                        if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{Services.Paths.DataDir}\"") { UseShellExecute = true });
                        else System.Diagnostics.Process.Start("xdg-open", new[] { Services.Paths.DataDir });
                    }
                    catch (Exception ex) { Services.Report(ex.Message, true); }
                })));
        var exp = new Expander { Header = Ui.Txt("Advanced (encoder, self-test, diagnostics)", "strong"), Content = body, IsExpanded = false };
        return Ui.Card(exp, "card");
    }

    private async Task ShowReportAsync(SelfTest.Report report)
    {
        var list = Ui.Col(4, report.Items.Select(i => (Control)Ui.Txt($"{(i.Ok ? "✓" : "✗")} ".Replace("✓", "OK ").Replace("✗", "! ") + $"{i.Name}: {i.Detail}", i.Ok ? "mint small" : "coral small")).ToArray());
        var w = new Window
        {
            Title = "AdoClipper self-test", Width = 640, Height = 460, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        w.Content = Ui.Card(Ui.Col(10, Ui.Txt("Self-test results", "h2"), Ui.Txt(report.Summary, "muted"),
            new ScrollViewer { Content = list, Height = 250 }, Ui.Btn("Close", "primary", () => w.Close())), "card", new Thickness(16));
        if (Services.Main != null) await w.ShowDialog(Services.Main); else w.Show();
    }

    // ---------- Hotkey capture ----------

    private void OnCaptureKey(object? sender, KeyEventArgs e)
    {
        if (_listening == null) return;
        var name = KeyName(e.Key);
        e.Handled = true;
        if (e.Key == Key.Escape) { CancelListening(); return; }
        if (name == null) return;
        ApplyHotkey(name);
    }

    private void OnCaptureMouse(object? sender, PointerPressedEventArgs e)
    {
        if (_listening == null) return;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        string? name = kind switch
        {
            PointerUpdateKind.XButton1Pressed => "XButton1",
            PointerUpdateKind.XButton2Pressed => "XButton2",
            _ => null,
        };
        if (name == null) return;
        e.Handled = true;
        ApplyHotkey(name);
    }

    private void CancelListening()
    {
        if (_listening != null && _listeningButton != null)
        {
            var a = _listening.Value;
            _listeningButton.Content = HotkeyNames.Display(CurrentValue(a));
        }
        _listening = null; _listeningButton = null;
    }

    private string CurrentValue(HotkeyAction a) => a switch
    {
        HotkeyAction.SaveClip => S.Hotkeys.SaveClip, HotkeyAction.GrabMore => S.Hotkeys.GrabMore, HotkeyAction.SaveClip2Min => S.Hotkeys.SaveClip2Min,
        HotkeyAction.SaveClip5Min => S.Hotkeys.SaveClip5Min, HotkeyAction.ToggleRecord => S.Hotkeys.ToggleRecord, HotkeyAction.Bookmark => S.Hotkeys.Bookmark,
        HotkeyAction.Screenshot => S.Hotkeys.Screenshot, _ => S.Hotkeys.MuteMic,
    };

    private void ApplyHotkey(string name)
    {
        var a = _listening!.Value;
        var h = S.Hotkeys;
        // If another action already uses this key, clear the old one so two actions never fight.
        void ClearDuplicates()
        {
            if (a != HotkeyAction.SaveClip && h.SaveClip == name) h.SaveClip = "";
            if (a != HotkeyAction.GrabMore && h.GrabMore == name) h.GrabMore = "";
            if (a != HotkeyAction.SaveClip2Min && h.SaveClip2Min == name) h.SaveClip2Min = "";
            if (a != HotkeyAction.SaveClip5Min && h.SaveClip5Min == name) h.SaveClip5Min = "";
            if (a != HotkeyAction.ToggleRecord && h.ToggleRecord == name) h.ToggleRecord = "";
            if (a != HotkeyAction.Bookmark && h.Bookmark == name) h.Bookmark = "";
            if (a != HotkeyAction.Screenshot && h.Screenshot == name) h.Screenshot = "";
            if (a != HotkeyAction.MuteMic && h.MuteMic == name) h.MuteMic = "";
        }
        ClearDuplicates();
        switch (a)
        {
            case HotkeyAction.SaveClip: h.SaveClip = name; break;
            case HotkeyAction.GrabMore: h.GrabMore = name; break;
            case HotkeyAction.SaveClip2Min: h.SaveClip2Min = name; break;
            case HotkeyAction.SaveClip5Min: h.SaveClip5Min = name; break;
            case HotkeyAction.ToggleRecord: h.ToggleRecord = name; break;
            case HotkeyAction.Bookmark: h.Bookmark = name; break;
            case HotkeyAction.Screenshot: h.Screenshot = name; break;
            case HotkeyAction.MuteMic: h.MuteMic = name; break;
        }
        if (_listeningButton != null) _listeningButton.Content = HotkeyNames.Display(name);
        _listening = null; _listeningButton = null;
        Save();
        // Refresh all key boxes because a duplicate may have been cleared.
        foreach (var (act, btn) in _hotkeyButtons) btn.Content = HotkeyNames.Display(CurrentValue(act));
        if (HotkeyNames.IsRiskyInGames(name))
            Services.Report($"\"{name}\" is a key many games use. It works, but the game will also see it. Pick an F-key if that is a problem.", true);
        else Services.Report($"Hotkey set to {HotkeyNames.Display(name)}. The key still reaches your game.", false);
    }

    private static string? KeyName(Key k)
    {
        if (k >= Key.F1 && k <= Key.F24) return "F" + ((int)k - (int)Key.F1 + 1);
        if (k >= Key.A && k <= Key.Z) return k.ToString();
        if (k >= Key.D0 && k <= Key.D9) return ((int)k - (int)Key.D0).ToString();
        if (k >= Key.NumPad0 && k <= Key.NumPad9) return "NumPad" + ((int)k - (int)Key.NumPad0);
        return k switch
        {
            Key.Space => "Space", Key.Tab => "Tab", Key.Enter => "Enter", Key.Back => "Backspace", Key.Delete => "Delete",
            Key.Insert => "Insert", Key.Home => "Home", Key.End => "End", Key.PageUp => "PageUp", Key.PageDown => "PageDown",
            Key.Left => "Left", Key.Up => "Up", Key.Right => "Right", Key.Down => "Down", Key.PrintScreen => "PrintScreen",
            Key.CapsLock => "CapsLock", Key.NumLock => "NumLock", Key.Scroll => "ScrollLock",
            Key.Multiply => "Multiply", Key.Add => "Add", Key.Subtract => "Subtract", Key.Decimal => "Decimal", Key.Divide => "Divide",
            Key.OemSemicolon => "Semicolon", Key.OemPlus => "Plus", Key.OemComma => "Comma", Key.OemMinus => "Minus",
            Key.OemPeriod => "Period", Key.OemQuestion => "Slash", Key.OemTilde => "Tilde", Key.OemOpenBrackets => "OpenBracket",
            Key.OemPipe => "Backslash", Key.OemCloseBrackets => "CloseBracket", Key.OemQuotes => "Quote",
            _ => null,
        };
    }

    public void Refresh() { }
}

/// <summary>Plain-language self-test used by the Settings page and the wizard.</summary>
public static class SelfTest
{
    public sealed record Item(string Name, bool Ok, string Detail);
    public sealed record Report(List<Item> Items, string Summary) { public bool AllOk => Items.All(i => i.Ok); }

    public static async Task<Report> RunAsync()
    {
        var items = new List<Item>();
        var c = Services.Controller;
        var s = c.Settings;

        // Capture: start a tiny buffer and see if real segments land.
        bool captureOk = false; string captureDetail;
        try
        {
            if (FfmpegLocator.Available)
            {
                var wasBuffering = c.ClipState == CaptureState.Buffering;
                if (wasBuffering) await c.StopClipBufferAsync();
                var (started, startErr) = await c.StartClipBufferAsync();
                if (started)
                {
                    captureOk = await c.Buffer!.WaitForFirstSegmentAsync(8000);
                    captureDetail = captureOk ? $"Capture works ({c.Buffer.SegmentSeconds} s segment written)." : "Capture started but wrote no segment in 8 seconds. Try a different capture target.";
                }
                else captureDetail = startErr ?? "Capture did not start.";
                await c.StopClipBufferAsync();
                if (wasBuffering) await c.StartClipBufferAsync();
            }
            else captureDetail = "FFmpeg was not found in the tools folder.";
        }
        catch (Exception ex) { captureDetail = "Capture test failed: " + ex.Message; }
        items.Add(new Item("Screen capture", captureOk, captureDetail));

        // Audio: check the capture spec includes audio and a test clip has an audio stream.
        try
        {
            var segDir = Path.Combine(Services.Paths.BufferDir);
            var last = Directory.Exists(segDir) ? Directory.GetFiles(segDir, "*.mkv", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null;
            // The buffer is cleared when stopping, so probe the newest clip in the library instead when the buffer is empty.
            last ??= Directory.Exists(s.EffectiveClipsFolder) ? Directory.GetFiles(s.EffectiveClipsFolder, "*.mp4", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null;
            if (last != null)
            {
                var info = await Ffprobe.ProbeAsync(last);
                items.Add(new Item("Sound", info?.HasAudio == true, info?.HasAudio == true ? "Audio track found with picture." : "No audio track found. Check the system sound device and microphone settings."));
            }
            else items.Add(new Item("Sound", false, "No footage to test yet. Save a test clip first."));
        }
        catch (Exception ex) { items.Add(new Item("Sound", false, "Sound test failed: " + ex.Message)); }

        items.Add(new Item("Encoder", c.Encoder.Chosen != EncoderKind.Libx264, c.Encoder.Chosen != EncoderKind.Libx264 ? $"{c.Encoder.Name} passed a real test encode." : "Only software encoding works right now. Update your graphics driver for Quick Sync. AdoClipper will warn you when software encoding is used."));

        // Folder.
        try
        {
            var folder = s.EffectiveClipsFolder;
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".adoclipper-write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            items.Add(new Item("Save folder", true, $"\"{folder}\" can be written."));
        }
        catch (Exception ex) { items.Add(new Item("Save folder", false, "The clips folder cannot be written: " + ex.Message + ". AdoClipper will use the fallback folder.")); }

        // Disk space.
        double free = Math.Min(DiskGuard.FreeGb(Services.Paths.DataDir), DiskGuard.FreeGb(s.EffectiveClipsFolder));
        items.Add(new Item("Disk space", free > s.Performance.MinFreeDiskGB, $"{free:0.0} GB free. Clip Mode pauses under {s.Performance.MinFreeDiskGB:0.##} GB."));

        // Hotkeys.
        var missing = new[] { ("Save clip", s.Hotkeys.SaveClip), ("Grab more", s.Hotkeys.GrabMore), ("Record", s.Hotkeys.ToggleRecord) }.Where(x => !HotkeyNames.IsValid(x.Item2)).Select(x => x.Item1).ToList();
        bool hkWindows = OperatingSystem.IsWindows();
        items.Add(new Item("Hotkeys", missing.Count == 0, missing.Count == 0 ? $"Save clip = {HotkeyNames.Display(s.Hotkeys.SaveClip)}, grab more = {HotkeyNames.Display(s.Hotkeys.GrabMore)}, record = {HotkeyNames.Display(s.Hotkeys.ToggleRecord)}." + (hkWindows ? "" : " (Global key watching is Windows-only; this test ran on another system.)") : "These hotkeys are not set: " + string.Join(", ", missing)));

        int ok = items.Count(i => i.Ok);
        string summary = ok == items.Count ? $"All {items.Count} checks passed. You are ready to play!" : $"{ok} of {items.Count} checks passed. Look at the lines marked with ! below.";
        return new Report(items, summary);
    }
}
