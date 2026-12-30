using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace AdoClipper.App;

/// <summary>Tiny helpers so pages read like plain sentences and stay consistent.</summary>
public static class Ui
{
    public static IBrush C(string key) => Pal.Current switch
    {
        var p when key == "Bg" => new ImmutableSolidColorBrush(p.Bg),
        var p when key == "Panel" => new ImmutableSolidColorBrush(p.Panel),
        var p when key == "Panel2" => new ImmutableSolidColorBrush(p.Panel2),
        var p when key == "Pink" => new ImmutableSolidColorBrush(p.Pink),
        var p when key == "Lavender" => new ImmutableSolidColorBrush(p.Lavender),
        var p when key == "Mint" => new ImmutableSolidColorBrush(p.Mint),
        var p when key == "Sky" => new ImmutableSolidColorBrush(p.Sky),
        var p when key == "Butter" => new ImmutableSolidColorBrush(p.Butter),
        var p when key == "Coral" => new ImmutableSolidColorBrush(p.Coral),
        var p when key == "Cyan" => new ImmutableSolidColorBrush(p.Cyan),
        var p when key == "Text" => new ImmutableSolidColorBrush(p.Text),
        var p when key == "Muted" => new ImmutableSolidColorBrush(p.Muted),
        _ => new ImmutableSolidColorBrush(Pal.Current.Text),
    };

    public static TextBlock Txt(string text, string classes = "", double? size = null)
    {
        var t = new TextBlock { Text = text };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) t.Classes.Add(c);
        if (size != null) t.FontSize = size.Value;
        return t;
    }

    public static Button Btn(string text, string classes, Action onClick, string? tip = null)
    {
        var b = new Button { Content = text };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) b.Classes.Add(c);
        b.Click += (_, _) => { try { onClick(); } catch (Exception ex) { Services.Report("Something went wrong: " + ex.Message, true); } };
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    public static Button IconBtn(string glyph, string tip, Action onClick, string classes = "ghost small")
    {
        var b = new Button { Content = glyph, FontSize = 15 };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) b.Classes.Add(c);
        b.Click += (_, _) => { try { onClick(); } catch (Exception ex) { Services.Report("Something went wrong: " + ex.Message, true); } };
        ToolTip.SetTip(b, tip);
        return b;
    }

    public static Border Card(Control child, string classes = "card", Thickness? margin = null)
    {
        var b = new Border { Child = child };
        foreach (var c in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) b.Classes.Add(c);
        if (margin != null) b.Margin = margin.Value;
        return b;
    }

    public static StackPanel Col(double spacing = 10, params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static StackPanel Row(double spacing = 10, params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static WrapPanel Wrap(double hSpacing = 10, double vSpacing = 10, params Control[] children)
    {
        var p = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) { c.Margin = new Thickness(0, 0, hSpacing, vSpacing); p.Children.Add(c); }
        return p;
    }

    public static Border Chip(string text, string colorKey = "Pink")
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(10, 4),
            Background = Pal.Brush(WithAlpha(Pal.Current switch
            {
                var p when colorKey == "Pink" => p.Pink,
                var p when colorKey == "Mint" => p.Mint,
                var p when colorKey == "Sky" => p.Sky,
                var p when colorKey == "Butter" => p.Butter,
                var p when colorKey == "Coral" => p.Coral,
                var p when colorKey == "Cyan" => p.Cyan,
                _ => Pal.Current.Lavender,
            }, 0x33)),
            Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.Bold, Foreground = C(colorKey), TextWrapping = TextWrapping.NoWrap },
        };
        return b;
    }

    public static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    public static Border Divider() => new() { Height = 1, Margin = new Thickness(0, 8), Background = Pal.Brush(WithAlpha(Pal.Current.Muted, 0x33)) };

    public static Avalonia.Controls.Shapes.Path Icon(string glyph, double size = 20, string? colorKey = null, bool filled = false)
    {
        var data = glyph switch
        {
            "home" => "M3 11.5 L12 3.5 L21 11.5 V20.5 H14.5 V14 H9.5 V20.5 H3 Z",
            "clips" => "M6.2 5.2 A2.8 2.8 0 1 0 6.2 10.8 A2.8 2.8 0 1 0 6.2 5.2 Z M6.2 13.2 A2.8 2.8 0 1 0 6.2 18.8 A2.8 2.8 0 1 0 6.2 13.2 Z M8.6 9.6 L20 18 M8.6 14.4 L20 6",
            "record" => "M12 4 A8 8 0 1 0 12 20 A8 8 0 1 0 12 4 Z",
            "editor" => "M4 20 L8.5 19 L20 7.5 L16.5 4 L5 15.5 Z M14.5 6 L18 9.5",
            "settings" => "M12 8.5 A3.5 3.5 0 1 0 12 15.5 A3.5 3.5 0 1 0 12 8.5 Z M12 2.5 V5.2 M12 18.8 V21.5 M2.5 12 H5.2 M18.8 12 H21.5 M5.3 5.3 L7.2 7.2 M16.8 16.8 L18.7 18.7 M18.7 5.3 L16.8 7.2 M7.2 16.8 L5.3 18.7",
            "perf" => "M3.5 17 A9 9 0 1 1 20.5 17 M12 17 L15.6 9.6 M12 17 A1 1 0 1 0 12 17.1",
            "help" => "M8.5 9 A3.8 3.8 0 1 1 14.6 12.2 C12.8 13.2 12 14 12 15.4 M12 18.4 V18.9",
            "play" => "M7 4.5 L19 12 L7 19.5 Z",
            "pause" => "M7 5 H10.5 V19 H7 Z M13.5 5 H17 V19 H13.5 Z",
            "stop" => "M6 6 H18 V18 H6 Z",
            "scissors" => "M6.2 5.2 A2.8 2.8 0 1 0 6.2 10.8 A2.8 2.8 0 1 0 6.2 5.2 Z M8.6 9.6 L20 18 M8.6 14.4 L20 6",
            _ => "M4 12 H20 M12 4 V20",
        };
        var p = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Width = size, Height = size, Stretch = Stretch.Uniform,
            Stroke = C(colorKey ?? "Text"), StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            Fill = filled ? C(colorKey ?? "Pink") : Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        return p;
    }

    /// <summary>Little decorative sparkles and hearts. Used lightly and never behind small text.</summary>
    public static Canvas Sparkles(int count, double width, double height, string colorKey = "Butter", int seed = 7)
    {
        var c = new Canvas { Width = width, Height = height, IsHitTestVisible = false, Opacity = 0.7 };
        var rnd = new Random(seed);
        for (int i = 0; i < count; i++)
        {
            double x = rnd.NextDouble() * width, y = rnd.NextDouble() * height, s = 5 + rnd.NextDouble() * 8;
            Control star;
            if (i % 4 == 0)
            {
                star = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse($"M{s * 0.5} 0 L{s * 0.62} {s * 0.38} L{s} {s * 0.5} L{s * 0.62} {s * 0.62} L{s * 0.5} {s} L{s * 0.38} {s * 0.62} L0 {s * 0.5} L{s * 0.38} {s * 0.38} Z"), Fill = C(colorKey), Stretch = Stretch.Uniform, Width = s, Height = s };
            }
            else if (i % 4 == 1)
            {
                star = new Ellipse { Width = s * 0.5, Height = s * 0.5, Fill = C(i % 8 == 1 ? "Lavender" : "Pink"), Opacity = 0.8 };
            }
            else if (i % 4 == 2)
            {
                // tiny heart
                star = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse($"M{s * 0.5} {s * 0.9} C{s * 0.05} {s * 0.55} {s * 0.1} {s * 0.1} {s * 0.5} {s * 0.32} C{s * 0.9} {s * 0.1} {s * 0.95} {s * 0.55} {s * 0.5} {s * 0.9} Z"), Fill = C("Pink"), Stretch = Stretch.Uniform, Width = s, Height = s, Opacity = 0.85 };
            }
            else
            {
                star = new Ellipse { Width = s * 0.3, Height = s * 0.3, Fill = C("Sky"), Opacity = 0.8 };
            }
            Canvas.SetLeft(star, x); Canvas.SetTop(star, y);
            c.Children.Add(star);
        }
        return c;
    }

    /// <summary>Cheap page-in animation: slide + fade using render transitions (no timers, no layout work).</summary>
    public static void SlideFadeIn(Control target, bool fromRight = true, int delayMs = 0)
    {
        if (!Services.AnimationsOn) { target.Opacity = 1; return; }
        var tt = new TranslateTransform(fromRight ? 26 : -26, 0);
        target.RenderTransform = tt;
        target.Opacity = 0;
        target.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(300), Easing = new Avalonia.Animation.Easings.CubicEaseOut(), Delay = TimeSpan.FromMilliseconds(delayMs) },
            new Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = new Avalonia.Animation.Easings.CubicEaseOut(), Delay = TimeSpan.FromMilliseconds(delayMs) },
        };
        Dispatcher.UIThread.Post(() =>
        {
            if (Services.AnimationsOn) { target.Opacity = 1; target.RenderTransform = new TranslateTransform(0, 0); }
        }, DispatcherPriority.Background);
        _ = tt;
    }

    public static void StaggerIn(Control root, bool enabled) => SlideFadeIn(root, true, 0);
}

/// <summary>Global services and tiny helpers shared by all pages.</summary>
public static class Services
{
    public static AdoClipper.Core.SessionController Controller = null!;
    public static AdoClipper.Core.AppPaths Paths = null!;
    public static AdoClipper.Core.SettingsStore Store = null!;
    public static AdoClipper.Core.AppSettings Settings => Controller.Settings;
    public static bool AnimationsOn => Controller.Settings.Appearance.Animations;
    public static Action<string, bool>? OnToast;
    public static Action<string>? OnNavigate;
    public static MainWindow? Main;

    public static void Report(string message, bool error = false)
    {
        if (error) AdoClipper.Core.Log.Warn("UI: " + message);
        OnToast?.Invoke(message, error);
    }
}
