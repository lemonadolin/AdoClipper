using System.Runtime.InteropServices;
using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AdoClipper.App;

public interface IPage
{
    void Refresh();
}

public sealed class MainWindow : Window
{
    private readonly ContentControl _host = new();
    private readonly TextBlock _pageTitle = new();
    private readonly StackPanel _headerChips = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<string, Button> _nav = new();
    private readonly StackPanel _navPanel = new() { Spacing = 2 };
    private readonly TextBlock _toastText = new();
    private readonly Border _toast = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4.5) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly AdoMascot _sideAdo = new() { Width = 58, Height = 58 };
    private readonly Grid _root = new();
    private readonly Canvas _fx = new() { IsHitTestVisible = false };
    private Control? _current;
    private string _page = "Home";

    private static readonly (string Key, string Label, string Icon)[] NavItems =
    {
        ("Home", "Home", "home"), ("Clips", "Clips", "clips"), ("Recordings", "Recordings", "record"),
        ("Editor", "Editor", "editor"), ("Settings", "Settings", "settings"), ("Performance", "Performance", "perf"), ("Help", "Help", "help"),
    };

    public MainWindow()
    {
        Title = "AdoClipper";
        Width = 1280; Height = 820; MinWidth = 1020; MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // Sidebar.
        var logo = Ui.Row(10,
            _sideAdo,
            Ui.Col(0, Ui.Txt("AdoClipper", "h2"), Ui.Txt("your tiny clip buddy", "muted small")));
        logo.Margin = new Thickness(18, 20, 10, 14);
        foreach (var (key, label, icon) in NavItems)
        {
            var btn = new Button { Content = Ui.Row(10, Ui.Icon(icon, 18), Ui.Txt(label, "", 15)) };
            btn.Classes.Add("nav");
            btn.Click += (_, _) => Navigate(key);
            _nav[key] = btn;
            _navPanel.Children.Add(btn);
        }
        var sideBottom = Ui.Col(6,
            Ui.Card(Ui.Col(4,
                Ui.Txt("Like it quiet?", "small strong"),
                Ui.Btn("Low-impact mode", "ghost small", ToggleLowImpact, "One switch: lower FPS, shorter buffer, pause thumbnails and turn animations off. Keeps your game smooth.")), "card2"),
            Ui.Txt("v2.0 · everything stays on your PC", "muted small"));
        sideBottom.Margin = new Thickness(14, 0, 14, 14);
        var sideDock = new DockPanel();
        DockPanel.SetDock(logo, Dock.Top);
        DockPanel.SetDock(sideBottom, Dock.Bottom);
        var sideScroll = new ScrollViewer { Content = _navPanel, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        sideDock.Children.Add(logo);
        sideDock.Children.Add(sideBottom);
        sideDock.Children.Add(sideScroll);
        var sidebar = new Border { Classes = { "sidebar" }, Width = 228, Child = sideDock };

        // Header.
        _pageTitle.Classes.Add("h1");
        var header = new Grid { Margin = new Thickness(28, 22, 28, 6), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(_pageTitle);
        Grid.SetColumn(_headerChips, 1);
        header.Children.Add(_headerChips);

        // Toast.
        _toast.Classes.Add("toast");
        _toast.Child = Ui.Row(10, Ui.Icon("scissors", 16, "Pink"), _toastText);
        _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _toast.VerticalAlignment = VerticalAlignment.Bottom;
        _toast.Margin = new Thickness(0, 0, 0, 22);
        _toast.MaxWidth = 760;
        _toast.IsVisible = false;
        _toast.ZIndex = 50;
        _toastText.MaxWidth = 640;
        _toastText.TextWrapping = TextWrapping.Wrap;

        // Content host.
        _host.Margin = new Thickness(28, 4, 28, 20);
        var pageLayer = new Grid();
        pageLayer.Children.Add(_host);
        pageLayer.Children.Add(_toast);
        pageLayer.Children.Add(_fx);

        var main = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        main.Children.Add(header);
        Grid.SetRow(pageLayer, 1);
        main.Children.Add(pageLayer);

        _root.ColumnDefinitions = new ColumnDefinitions("Auto,*");
        Grid.SetColumn(sidebar, 0); Grid.SetColumn(main, 1);
        _root.Children.Add(sidebar);
        _root.Children.Add(main);
        Content = _root;

        // Subtle sparkles in the sidebar background, never behind small text.
        _sideAdo.State = AdoState.Ready;
        _sideAdo.Breathing = Services.Settings.Appearance.AdoEnabled && Services.Settings.Appearance.AdoIdleBreathing;

        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toast.IsVisible = false; };
        _tick.Tick += (_, _) => UpdateHeader();
        _tick.Start();

        var c = Services.Controller;
        c.StateChanged += () => Dispatcher.UIThread.Post(() => { UpdateHeader(); (_current as IPage)?.Refresh(); });
        c.Notice += msg => Dispatcher.UIThread.Post(() => ShowToast(msg, false));
        c.Stage += msg => Dispatcher.UIThread.Post(() => ShowToast(msg, false, 1.6));
        c.ClipSaved += (outcome, pending) => Dispatcher.UIThread.Post(() => OnClipSaved(outcome));
        c.RecordSaved += outcome => Dispatcher.UIThread.Post(() => OnRecordSaved(outcome));
        c.PeekReady += (info, isUpdate) => Dispatcher.UIThread.Post(() => OnPeek(info, isUpdate));
        c.PeekMessage += msg => Dispatcher.UIThread.Post(() => ShowToast(msg, false));
        Services.OnToast = (msg, err) => Dispatcher.UIThread.Post(() => ShowToast(msg, err));
        Services.OnNavigate = p => Dispatcher.UIThread.Post(() => Navigate(p));

        RewindPeekWindow.CloseCurrent();
        Navigate("Home");
        UpdateHeader();
        Closed += async (_, _) =>
        {
            try { _tick.Stop(); RewindPeekWindow.CloseCurrent(); await Services.Controller.DisposeAsync(); } catch { }
            (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        };
    }

    public void ClosePeek() => RewindPeekWindow.CloseCurrent();
    public string CurrentPage => _page;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_current is EditorPage ep && ep.HandleKey(e.Key)) { e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    private void ToggleLowImpact()
    {
        var s = Services.Settings;
        s.Performance.LowImpact = !s.Performance.LowImpact;
        s.Appearance.Animations = !s.Performance.LowImpact;
        Services.Controller.ApplySettings(s);
        ShowToast(s.Performance.LowImpact ? "Low-impact mode is on. Animations and extra background work are off." : "Low-impact mode is off.", false);
        BuildCurrent();
    }

    public void Navigate(string page)
    {
        _page = page;
        foreach (var (k, b) in _nav) b.Classes.Set("active", k == page);
        _pageTitle.Text = page == "Clips" ? "Clips" : page;
        BuildCurrent();
    }

    private void BuildCurrent()
    {
        Control view = _page switch
        {
            "Home" => new HomePage(this),
            "Clips" => new LibraryPage("clip"),
            "Recordings" => new LibraryPage("recording"),
            "Editor" => new EditorPage(),
            "Settings" => new SettingsPage(this),
            "Performance" => new PerformancePage(),
            "Help" => new HelpPage(),
            _ => new HomePage(this),
        };
        _current = view;
        _host.Content = view;
        Ui.SlideFadeIn(view, true, 0);
        UpdateHeader();
    }

    public void UpdateHeader()
    {
        var c = Services.Controller;
        var s = c.Settings;
        _headerChips.Children.Clear();
        if (c.Mode == AppMode.Clip)
        {
            _headerChips.Children.Add(Ui.Chip("✂ Clip Mode", "Pink"));
            _headerChips.Children.Add(Ui.Chip(c.ClipState switch
            {
                CaptureState.Buffering => $"● Ready · last {c.BufferSeconds:0} s in buffer",
                CaptureState.PausedByDisk => "Paused: low disk space",
                _ => "Not capturing",
            }, c.ClipState == CaptureState.Buffering ? "Mint" : "Butter"));
        }
        else
        {
            _headerChips.Children.Add(Ui.Chip("● Record Mode", "Cyan"));
            _headerChips.Children.Add(Ui.Chip(c.IsRecording ? (c.IsRecordingPaused ? $"Paused · {FormatElapsed(c.Records.ElapsedSeconds)}" : $"Recording · {FormatElapsed(c.Records.ElapsedSeconds)}") : "Not recording", c.IsRecording ? "Coral" : "Muted" == "" ? "Sky" : "Sky"));
        }
        if (s.Performance.LowImpact) _headerChips.Children.Add(Ui.Chip("Low impact", "Lavender"));

        // Mascot state tells the story at a glance.
        _sideAdo.State = c.Mode == AppMode.Record && c.IsRecording ? AdoState.Recording
            : c.Mode == AppMode.Clip && c.ClipState == CaptureState.Buffering ? AdoState.Ready
            : (c.IsRecording || c.ClipState == CaptureState.PausedByDisk) ? AdoState.Worried : AdoState.Sleep;
    }

    public static string FormatElapsed(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    public void ShowToast(string message, bool error, double seconds = 4.5)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _toastText.Text = message;
        _toastText.Foreground = error ? Ui.C("Coral") : Ui.C("Text");
        _toast.BorderBrush = error ? Ui.C("Coral") : Ui.C("Pink");
        _toast.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(error ? 7 : seconds);
        _toastTimer.Start();
    }

    // ---------- Events from the engine ----------

    private void OnClipSaved(SaveOutcome o)
    {
        if (!o.Success) { ShowToast(o.Message, true); _sideAdo.State = AdoState.Worried; return; }
        _sideAdo.State = AdoState.Cheer;
        ShowToast(o.Message, false, 5);
        try { if (Services.Settings.SaveSound && OperatingSystem.IsWindows()) MessageBeep(0x40); } catch { }
        Celebrate(o.FilePath);
        (_current as IPage)?.Refresh();
    }

    private void OnRecordSaved(RecordOutcome o)
    {
        _sideAdo.State = o.Success ? AdoState.Ready : AdoState.Worried;
        ShowToast(o.Message, !o.Success, 6);
        (_current as IPage)?.Refresh();
    }

    private void OnPeek(PeekInfo info, bool isUpdate)
    {
        bool shown = RewindPeekWindow.ShowOrUpdate(info, isUpdate, this, HotkeyNames.Display(Services.Settings.Hotkeys.GrabMore));
        if (!shown)
        {
            // Fallback: sound + a message in the app. Never let the card appear in recordings.
            try { if (OperatingSystem.IsWindows()) MessageBeep(0x40); } catch { }
            ShowToast(info.Label + (isUpdate ? " (updated)" : "") + " — the peek card cannot be hidden from capture on this system, so it stays off.", false, 6);
            return;
        }
        try { if (Services.Settings.SaveSound && OperatingSystem.IsWindows()) MessageBeep(0x40); } catch { }
    }

    /// <summary>Cheap celebration: a burst of little shapes and a thumbnail that flies to the Clips button.</summary>
    private void Celebrate(string? clipPath)
    {
        if (!Services.AnimationsOn) return;
        var p = Pal.Current;
        var rnd = new Random();
        Color[] colors = { p.Pink, p.Butter, p.Mint, p.Sky, p.Lavender };
        for (int i = 0; i < 14; i++)
        {
            var size = 6 + rnd.NextDouble() * 8;
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = size, Height = size, Fill = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(colors[i % colors.Length], 0.95), IsHitTestVisible = false };
            Canvas.SetLeft(dot, 40 + rnd.NextDouble() * 60);
            Canvas.SetTop(dot, 30 + rnd.NextDouble() * 40);
            _fx.Children.Add(dot);
            var tt = new TranslateTransform(0, 0);
            dot.RenderTransform = tt;
            dot.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(650), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
                new Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(650) },
            };
            double dx = (rnd.NextDouble() - 0.5) * 320, dy = (rnd.NextDouble() - 0.3) * 240;
            Dispatcher.UIThread.Post(() => { dot.RenderTransform = new TranslateTransform(dx, dy); dot.Opacity = 0; }, DispatcherPriority.Background);
            DispatcherTimer.RunOnce(() => { try { _fx.Children.Remove(dot); } catch { } }, TimeSpan.FromMilliseconds(900));
        }
    }

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint uType);

    // ---------- Crash recovery ----------

    public void ShowRecovery(List<SessionJournal> sessions)
    {
        var list = Ui.Col(8);
        foreach (var j in sessions)
        {
            var id = j.Id;
            list.Children.Add(Ui.Card(Ui.Row(12,
                Ui.Icon("record", 20, "Butter"),
                Ui.Col(2, Ui.Txt($"Recording from {j.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}", "strong"), Ui.Txt("AdoClipper closed while this recording was still on. It can be recovered.", "muted small")),
                Ui.Btn("Recover", "primary small", async () =>
                {
                    ShowToast("Recovering the recording…", false, 2);
                    var o = await Services.Controller.RecoverAsync(j);
                    ShowToast(o.Message, !o.Success, 6);
                })), "card2"));
        }
        var w = new Window
        {
            Title = "Recover recordings", Width = 640, Height = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
            Content = Ui.Card(Ui.Col(12,
                Ui.Txt("Welcome back!", "h2"),
                Ui.Txt("It looks like AdoClipper did not close normally. Nothing is lost: recover the recording below, or close this window to skip.", "muted"),
                new ScrollViewer { Content = list, MaxHeight = 200 },
                Ui.Row(10, Ui.Btn("Later", "ghost", () => CloseRecovery(this)), Ui.Btn("Close", "primary", () => CloseRecovery(this)))), "card", new Thickness(18)),
        };
        void CloseRecovery(Window win) => win.Close();
        w.ShowDialog(this);
    }
}
