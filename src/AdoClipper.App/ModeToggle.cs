using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace AdoClipper.App;

/// <summary>The big jelly switch between Clip Mode (pink) and Record Mode (cyan).</summary>
public sealed class ModeToggle : UserControl
{
    private readonly Border _track;
    private readonly Border _thumb;
    private readonly TextBlock _clipLabel;
    private readonly TextBlock _recordLabel;
    private readonly Border _clipZone;
    private readonly Border _recordZone;
    private AppMode _mode = AppMode.Clip;
    public event Action<AppMode>? ModeChanged;

    public ModeToggle()
    {
        _track = new Border
        {
            Height = 68, Width = 420, CornerRadius = new CornerRadius(999), Padding = new Thickness(6),
            Background = Pal.Brush(Ui.WithAlpha(Pal.Current.Panel2, 0xCC)),
            ClipToBounds = true,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        _thumb = new Border
        {
            Width = 204, Height = 56, CornerRadius = new CornerRadius(999), HorizontalAlignment = HorizontalAlignment.Left,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Pal.Current.Pink, 0), new GradientStop(Pal.Current.Lavender, 1) },
            },
            BoxShadow = BoxShadows.Parse("0 6 18 0 #44000000"),
            Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.BackEaseOut() },
                new Avalonia.Animation.BrushTransition { Property = Border.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(320) },
            },
            IsHitTestVisible = false,
        };
        _clipLabel = new TextBlock { Text = "Clip Mode", FontWeight = FontWeight.Bold, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Pal.Brush(Pal.Current.OnAccent) };
        _recordLabel = new TextBlock { Text = "Record Mode", FontWeight = FontWeight.Bold, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Pal.Brush(Pal.Current.Muted) };

        _clipZone = new Border { Child = _clipLabel, Width = 204 };
        _recordZone = new Border { Child = _recordLabel, Width = 204 };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        Grid.SetColumn(_clipZone, 0); Grid.SetColumn(_recordZone, 1);
        grid.Children.Add(_clipZone); grid.Children.Add(_recordZone);
        var inner = new Grid();
        inner.Children.Add(_thumb);
        inner.Children.Add(grid);
        _track.Child = inner;
        Content = _track;

        _clipZone.PointerPressed += (_, _) => SetMode(AppMode.Clip, true);
        _recordZone.PointerPressed += (_, _) => SetMode(AppMode.Record, true);
        _clipZone.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        _recordZone.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        ApplyVisual(animate: false);
    }

    public AppMode Mode
    {
        get => _mode;
        set => SetMode(value, false);
    }

    private void SetMode(AppMode mode, bool fromUser)
    {
        if (_mode == mode && _thumb.RenderTransform is TranslateTransform) return;
        _mode = mode;
        ApplyVisual(animate: Services.AnimationsOn);
        if (fromUser) ModeChanged?.Invoke(mode);
    }

    private void ApplyVisual(bool animate)
    {
        bool rec = _mode == AppMode.Record;
        if (!animate) _thumb.Transitions = null;
        _thumb.RenderTransform = new TranslateTransform(rec ? 204 : 0, 0);
        if (!animate) _thumb.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new Avalonia.Animation.Easings.BackEaseOut() },
            new Avalonia.Animation.BrushTransition { Property = Border.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(320) },
        };
        var p = Pal.Current;
        _thumb.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = rec
                ? new GradientStops { new GradientStop(p.Cyan, 0), new GradientStop(p.Sky, 1) }
                : new GradientStops { new GradientStop(p.Pink, 0), new GradientStop(p.Lavender, 1) },
        };
        _clipLabel.Foreground = Pal.Brush(rec ? p.Muted : p.OnAccent);
        _recordLabel.Foreground = Pal.Brush(rec ? p.OnAccent : p.Muted);
    }
}
