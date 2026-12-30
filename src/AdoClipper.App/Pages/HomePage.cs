using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AdoClipper.App;

public sealed class HomePage : UserControl, IPage
{
    private readonly MainWindow _main;
    private readonly ModeToggle _toggle = new();
    private readonly AdoMascot _ado = new() { Width = 116, Height = 116, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 22, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sub = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
    private readonly Button _mainAction;
    private readonly Button _secondAction;
    private readonly StackPanel _durationChips = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly StackPanel _recent = new() { Spacing = 8 };
    private readonly TextBlock _heroHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _statusCard;
    private readonly Border _glow;
    private readonly TextBlock _grabHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private int _pulseFrame;

    public HomePage(MainWindow main)
    {
        _main = main;
        _sub.Classes.Add("muted");
        _heroHint.Classes.Add("muted");
        _heroHint.HorizontalAlignment = HorizontalAlignment.Center;
        _heroHint.TextAlignment = TextAlignment.Center;
        _grabHint.Classes.Add("muted");
        _grabHint.Classes.Add("small");

        _ado.State = AdoState.Ready;
        _mainAction = new Button { Classes = { "primary" }, FontSize = 17, Padding = new Thickness(32, 15), MinWidth = 250, HorizontalContentAlignment = HorizontalAlignment.Center };
        _mainAction.Click += async (_, _) =>
        {
            try { await RunMainAction(); }
            catch (Exception ex) { Services.Report("Something went wrong: " + ex.Message, true); }
        };
        _secondAction = new Button { Classes = { "ghost" }, IsVisible = false };
        _secondAction.Click += async (_, _) =>
        {
            try
            {
                var c = Services.Controller;
                if (c.Mode == AppMode.Record)
                {
                    if (c.IsRecordingPaused) await c.ResumeRecordingAsync(); else await c.PauseRecordingAsync();
                }
                else await c.GrabMoreAsync();
            }
            catch (Exception ex) { Services.Report("Something went wrong: " + ex.Message, true); }
        };

        _glow = new Border
        {
            CornerRadius = new CornerRadius(28), Background = Pal.Brush(Ui.WithAlpha(Pal.Current.Coral, 0x30)),
            BoxShadow = BoxShadows.Parse("0 0 26 6 #66FF8A8A"), IsVisible = false, IsHitTestVisible = false,
        };
        _statusCard = Ui.Card(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") });
        var statusInner = (Grid)_statusCard.Child!;
        statusInner.Children.Add(_ado);
        var right = Ui.Col(8, _status, _sub, Ui.Row(12, _mainAction, _secondAction), _durationChips, _grabHint);
        right.Margin = new Thickness(18, 0, 0, 0);
        Grid.SetColumn(right, 1);
        statusInner.Children.Add(right);

        // Hero: toggle + hint.
        _toggle.ModeChanged += async mode =>
        {
            try { await Services.Controller.SetModeAsync(mode); } catch (Exception ex) { Services.Report("Could not switch mode: " + ex.Message, true); }
            Refresh();
        };
        var hero = Ui.Card(Ui.Col(12,
            _toggle,
            _heroHint), "card");
        hero.HorizontalAlignment = HorizontalAlignment.Stretch;
        var heroCenter = new Border { Child = hero, HorizontalAlignment = HorizontalAlignment.Center };

        // Recent clips.
        var recentCard = Ui.Card(Ui.Col(10,
            Ui.Row(10, Ui.Txt("Recent clips", "h2"), Ui.Btn("Open library", "ghost small", () => _main.Navigate("Clips"))),
            _recent), "card");

        var homeCol = Ui.Col(16, heroCenter, new Grid { Children = { _glow, _statusCard } }, recentCard);
        homeCol.Margin = new Thickness(0, 4, 6, 12);
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = homeCol,
        };

        _toggle.Mode = Services.Controller.Mode;
        _pulse.Tick += (_, _) => PulseTick();
        AttachedToVisualTree += (_, _) => { _pulse.Start(); Refresh(); };
        DetachedFromVisualTree += (_, _) => _pulse.Stop();
        Refresh();
    }

    private void PulseTick()
    {
        var c = Services.Controller;
        bool rec = c.Mode == AppMode.Record && c.IsRecording && !c.IsRecordingPaused;
        _glow.IsVisible = rec;
        if (!rec || !Services.AnimationsOn) return;
        _pulseFrame++;
        double k = (Math.Sin(_pulseFrame * 0.22) + 1) / 2; // slow breathing glow
        _glow.Opacity = 0.35 + k * 0.45;
        if (_pulseFrame % 4 == 0) RefreshTimerOnly();
    }

    private void RefreshTimerOnly()
    {
        var c = Services.Controller;
        if (c.Mode == AppMode.Record && c.IsRecording) _sub.Text = SubText();
    }

    private string SubText()
    {
        var c = Services.Controller;
        var s = c.Settings;
        if (c.Mode == AppMode.Clip)
        {
            string limit = s.Clip.SizeLimitEnabled ? $"Size limit {s.Clip.SizeLimitMB:0.#} MB" : "No size limit";
            string buffer = c.BufferSeconds > 0.5 ? $"{c.BufferSeconds:0} s of footage in the buffer" : "the buffer is filling up";
            return $"{limit} · {buffer} · saved to {s.EffectiveClipsFolder}";
        }
        if (c.IsRecording)
        {
            long bytes = c.Records.CurrentBytes();
            string limit = s.Record.SizeLimitEnabled ? $"Limit {s.Record.SizeLimitMB:0.#} MB ({s.Record.LimitStrategy})" : "No size limit";
            return $"{(c.IsRecordingPaused ? "Paused" : "Recording")} · {FormatElapsed(c.Records.ElapsedSeconds)} · {SizeMath.BytesToMb(bytes):0.0} MB on disk · {limit}";
        }
        return "Nothing is being recorded. Press Start (or the record key) when your game is ready.";
    }

    private static string FormatElapsed(double sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, sec));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    private async Task RunMainAction()
    {
        var c = Services.Controller;
        if (c.Mode == AppMode.Clip)
        {
            if (c.ClipState != CaptureState.Buffering)
            {
                var (ok, err) = await c.StartClipBufferAsync();
                if (!ok) Services.Report(err ?? "Could not start Clip Mode.", true);
                Refresh();
                return;
            }
            _ = Task.Run(async () => { try { await c.SaveClipAsync(c.Settings.Clip.SaveDurationSeconds); } catch (Exception ex) { Log.Error("Save from button failed", ex); } });
            Services.Report("Saving your clip…", false);
            return;
        }
        if (!c.IsRecording)
        {
            if (!FfmpegLocator.Available)
            {
                Services.Report("FFmpeg was not found. Put ffmpeg.exe and ffprobe.exe in the tools folder next to AdoClipper.exe, then press Retry.", true);
                return;
            }
            // Optional countdown.
            int countdown = Math.Clamp(c.Settings.Record.CountdownSeconds, 0, 10);
            if (countdown > 0 && Services.AnimationsOn) await RunCountdownAsync(countdown);
            await c.StartRecordingAsync();
        }
        else await c.StopRecordingAsync();
        Refresh();
    }

    private async Task RunCountdownAsync(int seconds)
    {
        for (int i = seconds; i > 0; i--)
        {
            _status.Text = i.ToString();
            _status.FontSize = 64;
            _status.HorizontalAlignment = HorizontalAlignment.Center;
            await Task.Delay(800);
        }
        _status.FontSize = 22;
        _status.HorizontalAlignment = HorizontalAlignment.Left;
    }

    public void Refresh()
    {
        var c = Services.Controller;
        var s = c.Settings;
        _toggle.Mode = c.Mode;
        _durationChips.Children.Clear();

        if (c.Mode == AppMode.Clip)
        {
            string key = HotkeyNames.Display(s.Hotkeys.SaveClip);
            _heroHint.Text = "Clip Mode keeps the last few minutes of play on disk. Press your save key and AdoClipper saves the last part as a video. Your game keeps running.";
            _durationChips.Children.Add(Ui.Txt("Save length:", "muted small"));
            foreach (var sec in new[] { 30, 60, 120, 180, 300 })
            {
                int dur = sec;
                var label = Naming.FormatDuration(sec).Replace("00s", "");
                var b = Ui.Btn(label, "small " + (s.Clip.SaveDurationSeconds == sec ? "primary" : ""), () =>
                {
                    s.Clip.SaveDurationSeconds = dur;
                    Services.Controller.ApplySettings(s);
                    Refresh();
                }, $"Save the last {Naming.FormatDuration(sec)}");
                _durationChips.Children.Add(b);
            }
            if (!new[] { 30, 60, 120, 180, 300 }.Contains(s.Clip.SaveDurationSeconds))
                _durationChips.Children.Add(Ui.Chip($"{s.Clip.SaveDurationSeconds} s (custom)", "Lavender"));

            _mainAction.Content = c.ClipState == CaptureState.Buffering ? $"Save the last {Naming.FormatDuration(s.Clip.SaveDurationSeconds)}" : "Start Clip Mode";
            if (c.ClipState == CaptureState.Buffering) _mainAction.Classes.Set("primary", true);
            _secondAction.IsVisible = false;
            _grabHint.Text = $"Save keys: {HotkeyNames.Display(s.Hotkeys.SaveClip)} = {s.Clip.SaveDurationSeconds} s, {HotkeyNames.Display(s.Hotkeys.SaveClip2Min)} = 2 min, {HotkeyNames.Display(s.Hotkeys.SaveClip5Min)} = 5 min. After saving, Rewind Peek shows where the clip starts; press {HotkeyNames.Display(s.Hotkeys.GrabMore)} to grab more.";

            switch (c.ClipState)
            {
                case CaptureState.Buffering:
                    _status.Text = $"Ready! Press {key} to save the last {Naming.FormatDuration(s.Clip.SaveDurationSeconds)}.";
                    _ado.State = AdoState.Ready;
                    break;
                case CaptureState.PausedByDisk:
                    _status.Text = "Paused: disk space is low.";
                    _ado.State = AdoState.Worried;
                    break;
                default:
                    _status.Text = "Clip Mode is off.";
                    _ado.State = AdoState.Sleep;
                    break;
            }
        }
        else
        {
            _heroHint.Text = "Record Mode records from Start to Stop with no clip limit. Great for long sessions. If you turn on a size limit, AdoClipper splits, stops safely, or compresses to fit.";
            string key = HotkeyNames.Display(s.Hotkeys.ToggleRecord);
            bool rec = c.IsRecording;
            _mainAction.Content = rec ? "Stop recording" : "Start recording";
            _mainAction.Classes.Set("primary", !rec);
            _mainAction.Classes.Set("cyan", rec);
            _secondAction.IsVisible = rec;
            _secondAction.Content = c.IsRecordingPaused ? "Resume" : "Pause";
            _grabHint.Text = $"Record key: {key}. Bookmark key: {HotkeyNames.Display(s.Hotkeys.Bookmark)}. Recordings are saved to {s.EffectiveRecordingsFolder}.";
            if (rec)
            {
                _status.Text = c.IsRecordingPaused ? $"Paused at {FormatElapsed(c.Records.ElapsedSeconds)}." : $"Recording… {FormatElapsed(c.Records.ElapsedSeconds)}";
                _ado.State = AdoState.Recording;
            }
            else
            {
                _status.Text = $"Ready! Press {key} or the button to start recording.";
                _ado.State = AdoState.Ready;
            }
            _durationChips.Children.Add(Ui.Chip(s.Record.SizeLimitEnabled ? $"Size limit on: {s.Record.SizeLimitMB:0.#} MB · {s.Record.LimitStrategy}" : "No size limit", s.Record.SizeLimitEnabled ? "Butter" : "Mint"));
            _durationChips.Children.Add(Ui.Chip(s.Record.RecordSystemAudio ? "System sound: on" : "System sound: off", s.Record.RecordSystemAudio ? "Mint" : "Butter"));
            _durationChips.Children.Add(Ui.Chip(s.Record.RecordMicrophone ? "Microphone: on" : "Microphone: off", s.Record.RecordMicrophone ? "Pink" : "Butter"));
        }
        _sub.Text = SubText();
        RefreshRecent();
    }

    private void RefreshRecent()
    {
        _recent.Children.Clear();
        var s = Services.Settings;
        var items = LibraryService.Scan(new[] { s.EffectiveClipsFolder, s.EffectiveRecordingsFolder })
            .OrderByDescending(i => i.ModifiedUtc).Take(3).ToList();
        if (items.Count == 0)
        {
            _recent.Children.Add(Ui.Row(10,
                Ui.Txt("No clips yet. Your saved moments will appear here.", "muted"),
                Ui.Txt("Press your save key while playing to make the first one.", "muted")));
            return;
        }
        foreach (var it in items)
        {
            var path = it.Path;
            var thumb = new Image { Width = 120, Height = 68, Stretch = Stretch.UniformToFill };
            var holder = new Border { Width = 120, Height = 68, CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = Pal.Brush(Pal.Current.Panel2), Child = thumb };
            _ = LoadThumbAsync(thumb, it);
            var row = Ui.Card(Ui.Row(12,
                holder,
                Ui.Col(2,
                    Ui.Txt(it.DisplayName, "strong"),
                    Ui.Txt($"{it.DurationText} · {it.SizeText} · {it.DateText}", "muted small")),
                Ui.Btn("Open in editor", "ghost small", () => OpenInEditor(path))), "card2");
            _recent.Children.Add(row);
        }
    }

    private static async Task LoadThumbAsync(Image img, ClipItem it)
    {
        try
        {
            var p = await Services.Controller.Thumbs.GetAsync(it.Path, it.DurationSeconds);
            if (p != null && File.Exists(p))
            {
                using var fs = File.OpenRead(p);
                var bmp = new Bitmap(fs);
                await Dispatcher.UIThread.InvokeAsync(() => { img.Source = bmp; });
            }
        }
        catch (Exception ex) { Log.Debug($"Recent thumb: {ex.Message}"); }
    }

    private void OpenInEditor(string path)
    {
        if (_main.Content is Grid && _main.FindControl<ContentControl>("EditorHost") == null) { }
        // Navigator with the file: store a pending file for the editor page.
        EditorPage.PendingFile = path;
        _main.Navigate("Editor");
    }
}
