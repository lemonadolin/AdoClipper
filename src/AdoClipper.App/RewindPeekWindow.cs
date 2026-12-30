using System.Runtime.InteropServices;
using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AdoClipper.App;

/// <summary>
/// Rewind Peek card: a small click-through, no-activate card that shows where the clip starts.
/// On Windows it is excluded from capture with SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE).
/// </summary>
public sealed class RewindPeekWindow : Window
{
    private const uint WDA_NONE = 0x0, WDA_EXCLUDEFROMCAPTURE = 0x11;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_LAYERED = 0x80000;

    private readonly TextBlock _label, _note, _hint;
    private readonly Image[] _images = new Image[3];
    private readonly Border _card;
    private readonly DispatcherTimer _life;
    private int _generation;

    public bool ExclusionSupported { get; private set; } = true;
    public static bool IsOpen { get; private set; }

    public RewindPeekWindow()
    {
        Title = "AdoClipper Rewind Peek";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None };
        ExtendClientAreaToDecorationsHint = true;
        Width = 396; Height = 178;
        SizeToContent = SizeToContent.Manual;

        var p = Pal.Current;
        _label = Ui.Txt("Clip starts here", "strong", 15);
        _note = Ui.Txt("", "small butter");
        _note.IsVisible = false;
        _hint = Ui.Txt("Press F9 to grab more", "small", 11);
        _hint.Foreground = Ui.C("Muted");
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        for (int i = 0; i < 3; i++)
        {
            _images[i] = new Image { Width = 116, Height = 66, Stretch = Stretch.UniformToFill };
            var frame = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = Pal.Brush(p.Panel2), Child = _images[i], Width = 116, Height = 66 };
            strip.Children.Add(frame);
        }
        _card = new Border
        {
            CornerRadius = new CornerRadius(20),
            Background = Pal.Brush(p.Panel),
            BorderBrush = Pal.Brush(p.Pink),
            BorderThickness = new Thickness(2),
            Padding = new Thickness(14, 12),
            BoxShadow = BoxShadows.Parse("0 8 26 0 #66000000"),
            Child = Ui.Col(7, Ui.Row(8, Ui.Icon("scissors", 18, "Pink"), _label), strip, _note, _hint),
        };
        Content = _card;

        _life = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.1) };
        _life.Tick += (_, _) => FadeAway();
    }

    public static RewindPeekWindow? CurrentInstance { get; private set; }

    /// <summary>Show or update the card. Returns false when capture exclusion is not available (card stays off).</summary>
    private static bool _isUpdate;
    public static bool ShowOrUpdate(PeekInfo info, bool isUpdate, Window? owner, string grabKey)
    {
        _isUpdate = isUpdate; return ShowOrUpdateCore(info, isUpdate, owner, grabKey);
    }
    private static bool ShowOrUpdateCore(PeekInfo info, bool isUpdate, Window? owner, string grabKey)
    {
        try
        {
            var w = CurrentInstance;
            if (w == null)
            {
                w = new RewindPeekWindow();
                CurrentInstance = w;
                w.PositionAtCorner(owner);
                w.Show();
                w.ApplyWindowsTricks();
                if (!w.ExclusionSupported && OperatingSystem.IsWindows())
                {
                    // Never let the card appear in recordings: keep it off and tell the user.
                    w.Close();
                    CurrentInstance = null;
                    return false;
                }
            }
            w.Apply(info, grabKey);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Rewind Peek card could not show: {ex.Message}");
            return false;
        }
    }

    public static void CloseCurrent()
    {
        try { CurrentInstance?.Close(); } catch { }
        CurrentInstance = null;
    }

    private void PositionAtCorner(Window? owner)
    {
        try
        {
            var screen = owner != null ? owner.Screens.ScreenFromWindow(owner) : Screens.Primary;
            if (screen != null)
            {
                var wa = screen.WorkingArea;
                double scale = screen.Scaling;
                int x = wa.Right - (int)(Width * scale) - 22;
                int y = wa.Y + 22;
                Position = new PixelPoint(x, y);
            }
        }
        catch (Exception ex) { Log.Debug($"Peek position: {ex.Message}"); }
    }

    private void ApplyWindowsTricks()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var handle = TryGetHandle();
            if (handle == IntPtr.Zero) { ExclusionSupported = false; return; }
            int ex = GetWindowLong(handle, GWL_EXSTYLE);
            SetWindowLong(handle, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED);
            bool ok = SetWindowDisplayAffinity(handle, WDA_EXCLUDEFROMCAPTURE);
            // QA-only override: lets the layout be checked on systems where the exclusion call is unavailable (for example Wine).
            if (!ok && Environment.GetEnvironmentVariable("ADOCLIPPER_PEEK_FORCE") == "1")
            {
                Log.Warn("Rewind Peek: exclusion unavailable; ADOCLIPPER_PEEK_FORCE=1 is showing the card anyway (test only, never ship clips made this way).");
                ok = true;
            }
            ExclusionSupported = ok;
            Log.Info($"Rewind Peek: display affinity exclusion {(ok ? "on" : "NOT available")}.");
        }
        catch (Exception ex)
        {
            ExclusionSupported = false;
            Log.Warn($"Rewind Peek window flags failed: {ex.Message}");
        }
    }

    private IntPtr TryGetHandle()
    {
        try
        {
            // Avalonia exposes the Win32 HWND through TryGetPlatformHandle.
            var h = TryGetPlatformHandle();
            return h?.Handle ?? IntPtr.Zero;
        }
        catch { return IntPtr.Zero; }
    }

    protected override void OnClosed(EventArgs e)
    {
        IsOpen = false;
        if (ReferenceEquals(CurrentInstance, this)) CurrentInstance = null;
        try { _life.Stop(); } catch { }
        base.OnClosed(e);
    }

    private void Apply(PeekInfo info, string grabKey)
    {
        _generation++;
        _label.Text = info.Label;
        _note.IsVisible = !string.IsNullOrEmpty(info.Note);
        _note.Text = info.Note ?? "";
        _hint.Text = $"Press {grabKey} to grab more";
        for (int i = 0; i < 3; i++)
        {
            var frame = info.Frames.FirstOrDefault(f => Math.Abs(f.OffsetSeconds - i) < 0.01) ?? info.Frames.ElementAtOrDefault(i);
            if (frame != null && File.Exists(frame.Path))
            {
                try
                {
                    var old = _images[i].Source as IDisposable;
                    using var fs = File.OpenRead(frame.Path);
                    _images[i].Source = new Bitmap(fs);
                    old?.Dispose();
                }
                catch (Exception ex) { Log.Debug($"Peek image: {ex.Message}"); }
            }
            else _images[i].Source = null;
        }
        IsOpen = true;
        // Slide in + fade, stay, fade out.
        if (Services.AnimationsOn)
        {
            _card.Opacity = 0;
            var tt = new TranslateTransform(34, 0);
            _card.RenderTransform = tt;
            _card.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(230), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
                new Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(200) },
            };
            Dispatcher.UIThread.Post(() => { _card.Opacity = 1; _card.RenderTransform = new TranslateTransform(0, 0); }, DispatcherPriority.Background);
        }
        _life.Stop();
        _life.Interval = TimeSpan.FromMilliseconds(_isUpdate ? 3600 : 3200);
        _life.Start();
    }

    private void FadeAway()
    {
        _life.Stop();
        if (!Services.AnimationsOn) { Close(); return; }
        int gen = _generation;
        _card.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(260) },
            new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(260) },
        };
        _card.Opacity = 0;
        _card.RenderTransform = new TranslateTransform(20, 0);
        DispatcherTimer.RunOnce(() => { if (gen == _generation) Close(); }, TimeSpan.FromMilliseconds(300));
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
