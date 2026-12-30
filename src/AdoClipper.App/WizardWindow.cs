using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AdoClipper.App;

/// <summary>First-run wizard: folder, save key, duration, size limit, microphone, encoder check, then a test clip.</summary>
public sealed class WizardWindow : Window
{
    private readonly ContentControl _body = new();
    private readonly TextBlock _stepLabel = Ui.Txt("", "muted small");
    private readonly Button _back = new() { Content = "Back", Classes = { "ghost" } };
    private readonly Button _next = new() { Content = "Next", Classes = { "primary" } };
    private readonly AdoMascot _ado = new() { Width = 84, Height = 84 };
    private int _step;
    private int _total = 9;
    private string _testResult = "";
    private bool _testDone, _testRunning;

    private AppSettings S => Services.Controller.Settings;

    public WizardWindow()
    {
        Title = "Welcome to AdoClipper";
        Width = 760; Height = 580; CanResize = false; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _back.Click += async (_, _) => { if (_step > 0) { _step--; await RenderAsync(); } };
        _next.Click += async (_, _) => await NextAsync();
        Content = Ui.Card(Ui.Col(12,
            Ui.Row(12, _ado, Ui.Col(2, Ui.Txt("Welcome to AdoClipper", "h1"), _stepLabel)),
            Ui.Divider(),
            new ScrollViewer { Content = _body, Height = 320, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
            Ui.Row(10, _back, _next)), "card", new Thickness(22));
        _ = RenderAsync().ContinueWith(t => Log.Error("Wizard render failed: " + t.Exception?.GetBaseException().Message), TaskContinuationOptions.OnlyOnFaulted);
        AttachedToVisualTree += async (_, _) => await RenderAsync();
    }

    private async Task NextAsync()
    {
        if (_step == _total - 1) { Close(); return; }
        _step++;
        await RenderAsync();
    }

    private async Task RenderAsync()
    {
        _stepLabel.Text = $"Step {_step + 1} of {_total}";
        _back.IsVisible = _step > 0;
        _next.Content = _step == _total - 1 ? "Finish and start playing" : (_step == 6 && _testDone ? "Next" : "Next");
        _ado.State = AdoState.Ready;
        switch (_step)
        {
            case 0:
                _body.Content = Ui.Col(10,
                    Ui.Txt("AdoClipper saves the moments you want from your games: the last few seconds, or a full recording. It stays tiny and quiet while you play.", ""),
                    Ui.Txt("This short setup takes about one minute. Every step explains itself in a sentence, and you can change everything later in Settings.", "muted"),
                    Ui.Txt("Nothing leaves your PC. There are no accounts, no uploads and no ads.", "mint"));
                break;
            case 1:
                {
                    var box = new TextBox { Text = S.ClipsFolder, Width = 420 };
                    box.LostFocus += (_, _) => { if (!string.IsNullOrWhiteSpace(box.Text)) S.ClipsFolder = box.Text!.Trim(); };
                    _body.Content = Ui.Col(10,
                        Ui.Txt("Where should your clips be saved?", "h2"),
                        Ui.Txt("Pick a folder you can find easily. If it ever becomes unavailable, AdoClipper saves to your Videos\\AdoClipper folder and warns you.", "muted"),
                        Ui.Row(8, box, Ui.Btn("Browse…", "small", async () =>
                        {
                            var top = TopLevel.GetTopLevel(this);
                            var folders = top == null ? null : await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder", AllowMultiple = false });
                            var path = folders?.FirstOrDefault()?.TryGetLocalPath();
                            if (path != null) { S.ClipsFolder = path; box.Text = path; S.RecordingsFolder = path; }
                        })));
                    break;
                }
            case 2:
                {
                    var row = new WrapPanel();
                    foreach (var key in new[] { "F6", "F7", "F8", "F9", "F10", "F11", "F12", "F4", "Insert", "Home" })
                    {
                        var k = key;
                        var b = Ui.Btn(k, "small " + (S.Hotkeys.SaveClip == k ? "primary" : ""), () => { S.Hotkeys.SaveClip = k; _ = RenderAsync(); });
                        b.Margin = new Thickness(0, 0, 6, 6);
                        row.Children.Add(b);
                    }
                    _body.Content = Ui.Col(10,
                        Ui.Txt("Which key should save a clip?", "h2"),
                        Ui.Txt("Press this key while you play and AdoClipper saves the last seconds. F8 is the default because games rarely use it. You can pick any single key later, including mouse side buttons.", "muted"),
                        row,
                        Ui.Txt($"Save key: {HotkeyNames.Display(S.Hotkeys.SaveClip)}. Keys still reach your game.", "mint small"));
                    break;
                }
            case 3:
                {
                    var row = new WrapPanel();
                    foreach (var sec in new[] { 30, 60, 120, 180, 300 })
                    {
                        int d = sec;
                        var b = Ui.Btn(Naming.FormatDuration(sec).Replace("00s", "") + (sec == 30 ? " seconds" : ""), "small " + (S.Clip.SaveDurationSeconds == sec ? "primary" : ""), () => { S.Clip.SaveDurationSeconds = d; _ = RenderAsync(); });
                        b.Margin = new Thickness(0, 0, 6, 6);
                        row.Children.Add(b);
                    }
                    _body.Content = Ui.Col(10,
                        Ui.Txt("How long should a saved clip be?", "h2"),
                        Ui.Txt("You will get the last 30 seconds by default. The other save keys (F10 and F11) always give 2 and 5 minutes.", "muted"),
                        row);
                    break;
                }
            case 4:
                {
                    var row = new WrapPanel();
                    var options = new (string Label, bool On, double Mb)[] { ("Discord · 10 MB", true, 10), ("25 MB (recommended)", true, 25), ("50 MB", true, 50), ("100 MB", true, 100), ("No limit", false, 25) };
                    foreach (var o in options)
                    {
                        var opt = o;
                        bool sel = opt.On == S.Clip.SizeLimitEnabled && (!opt.On || Math.Abs(opt.Mb - S.Clip.SizeLimitMB) < 0.01);
                        var b = Ui.Btn(opt.Label, "small " + (sel ? "primary" : ""), () => { S.Clip.SizeLimitEnabled = opt.On; S.Clip.SizeLimitMB = opt.Mb; _ = RenderAsync(); });
                        b.Margin = new Thickness(0, 0, 6, 6);
                        row.Children.Add(b);
                    }
                    var plan = SizeMath.Plan(SizeMath.MbToBytes(Math.Max(5, S.Clip.SizeLimitEnabled ? S.Clip.SizeLimitMB : 25)), S.Clip.SaveDurationSeconds, S.Clip.Priority, 1920, 1080, 60);
                    _body.Content = Ui.Col(10,
                        Ui.Txt("How big may one clip be?", "h2"),
                        Ui.Txt("A saved clip is never bigger than this limit. Smaller is easier to share. You can change it any time.", "muted"),
                        row,
                        Ui.Txt(S.Clip.SizeLimitEnabled ? $"Right now: {S.Clip.SaveDurationSeconds} s at {S.Clip.SizeLimitMB:0.#} MB → about {plan.Height}p{plan.Fps}, {plan.Rating}." : "Right now: no size limit. Clips keep full quality and may be large.", "mint"));
                    break;
                }
            case 5:
                {
                    var mic = new TextBox { Text = S.Record.MicrophoneDevice, Width = 320, Watermark = "Microphone name (optional)" };
                    mic.LostFocus += (_, _) => S.Record.MicrophoneDevice = mic.Text ?? "";
                    _body.Content = Ui.Col(10,
                        Ui.Txt("Should recordings include your microphone?", "h2"),
                        Ui.Txt("Clip Mode always keeps game sound. The microphone is mainly for Record Mode. You can switch it off at any time with one click.", "muted"),
                        new CheckBox { Content = "Record my microphone in Record Mode", IsChecked = S.Record.RecordMicrophone, Command = null }.Also(cb =>
                        {
                            cb.IsCheckedChanged += (_, _) => S.Record.RecordMicrophone = cb.IsChecked == true;
                        }),
                        Ui.Row(8, Ui.Txt("Microphone device:", "muted small"), mic),
                        new CheckBox { Content = "Record system sound in Record Mode", IsChecked = S.Record.RecordSystemAudio }.Also(cb => cb.IsCheckedChanged += (_, _) => S.Record.RecordSystemAudio = cb.IsChecked == true));
                    break;
                }
            case 6:
                {
                    var items = Services.Controller.Encoder.Checks.Select(c => (Control)Ui.Txt($"{(c.Works ? "OK" : "Not available")} · {c.Name}" + (c.Works ? "" : $" — {c.Detail}"), c.Works ? "mint" : "muted")).ToList();
                    _body.Content = Ui.Col(10,
                        Ui.Txt("Encoder check", "h2"),
                        Ui.Txt("AdoClipper ran a tiny real test encode with each encoder. Hardware encoders keep your CPU free for your game.", "muted"),
                        Ui.Col(4, items.ToArray()),
                        Services.Controller.Encoder.Warning != "" ? Ui.Txt(Services.Controller.Encoder.Warning, "coral") : Ui.Txt($"Using: {Services.Controller.Encoder.Name}", "mint"),
                        Ui.Btn("Check again", "ghost small", async () => { await Services.Controller.InitializeAsync(); await RenderAsync(); }));
                    break;
                }
            case 7:
                {
                    double planMb = S.Clip.SizeLimitEnabled ? S.Clip.SizeLimitMB : 0;
                    _body.Content = Ui.Col(10,
                        Ui.Txt("Make a test clip", "h2"),
                        Ui.Txt($"AdoClipper will start Clip Mode for a few seconds, then save a short clip to \"{S.ClipsFolder}\". You can watch Rewind Peek appear and find the clip in your library.", "muted"),
                        Ui.Txt($"Settings: save key {HotkeyNames.Display(S.Hotkeys.SaveClip)} · length {Naming.FormatDuration(S.Clip.SaveDurationSeconds)} · {(S.Clip.SizeLimitEnabled ? $"size limit {planMb:0.#} MB" : "no size limit")} · encoder {Services.Controller.Encoder.Name}", "muted small"),
                        Ui.Btn(_testRunning ? "Making the test clip…" : (_testDone ? "Make another test clip" : "Make the test clip"), "primary", async () => await RunTestClipAsync()),
                        Ui.Txt(_testResult, _testDone && _testResult.StartsWith("Test clip saved") ? "mint" : "butter"));
                    break;
                }
            case 8:
            default:
                _ado.State = AdoState.Cheer;
                _body.Content = Ui.Col(10,
                    Ui.Txt("You are all set!", "h2"),
                    Ui.Txt($"Play your game. Press {HotkeyNames.Display(S.Hotkeys.SaveClip)} to save the last {Naming.FormatDuration(S.Clip.SaveDurationSeconds)}. A small Rewind Peek card shows where the clip starts. Press {HotkeyNames.Display(S.Hotkeys.GrabMore)} while it is up to grab more.", ""),
                    Ui.Txt("Switch to Record Mode at the top of Home for full recordings. Settings has hotkeys, size limits, themes and the Performance page.", "muted"),
                    Ui.Txt("One last thing: AdoClipper never injects into games or reads their memory. Please check the rules of competitive games about recording.", "muted small"));
                break;
        }
    }

    private async Task RunTestClipAsync()
    {
        if (_testRunning) return;
        _testRunning = true; _testResult = "Starting the capture and recording a few seconds of test video…"; await RenderAsync();
        try
        {
            var c = Services.Controller;
            var (ok, err) = await c.StartClipBufferAsync();
            if (!ok) { _testResult = "The capture could not start: " + err; _testRunning = false; await RenderAsync(); return; }
            await Task.Delay(4200);
            var outcome = await c.SaveClipAsync(3);
            _testResult = outcome != null && outcome.Success
                ? $"Test clip saved: {outcome.FilePath} ({SizeMath.BytesToMb(outcome.SizeBytes):0.00} MB). " + outcome.Message
                : "The test clip could not be saved: " + (outcome?.Message ?? "unknown error");
        }
        catch (Exception ex) { _testResult = "The test clip failed: " + ex.Message; }
        _testRunning = false; _testDone = true;
        await RenderAsync();
    }
}

internal static class ControlExt
{
    public static T Also<T>(this T c, Action<T> action) { action(c); return c; }
}
