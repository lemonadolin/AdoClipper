using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace AdoClipper.App;

public enum AdoState { Sleep, Ready, Recording, Cheer, Worried }

/// <summary>
/// Ado: an original little round blob who holds tiny scissors. Drawn with a few vector shapes so it stays cheap.
/// </summary>
public sealed class AdoMascot : Control
{
    private AdoState _state = AdoState.Ready;
    private double _breathe; // 0..1, only moves when breathing is on
    private DispatcherTimer? _timer;
    private int _frame;

    public AdoState State
    {
        get => _state;
        set { if (_state != value) { _state = value; _frame = 0; UpdateTimer(); InvalidateVisual(); } }
    }

    /// <summary>Idle breathing is off by default to save CPU. Only runs while attached, visible and allowed by settings.</summary>
    public bool Breathing
    {
        get => _timer != null;
        set { if (value != (_timer != null)) { _timer = null; _breathe = 0; UpdateTimer(); InvalidateVisual(); } }
    }

    private void UpdateTimer()
    {
        bool want = (Breathing && AttachedToVisualTree_IsVisible()) || _state == AdoState.Cheer || _state == AdoState.Recording;
        if (!want)
        {
            _timer?.Stop();
            return;
        }
        if (_timer == null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_state == AdoState.Cheer ? 60 : 140) };
            _timer.Tick += (_, _) =>
            {
                if (!IsEffectivelyVisible || !TopLevel.GetTopLevel(this)!.IsVisible) return; // never animate hidden windows
                _frame++;
                if (_state == AdoState.Cheer && _frame > 26) { State = AdoState.Ready; return; }
                _breathe = (Math.Sin(_frame * 0.45) + 1) / 2;
                InvalidateVisual();
            };
        }
        _timer.Start();
    }

    private bool AttachedToVisualTree_IsVisible() => IsEffectivelyVisible && TopLevel.GetTopLevel(this)?.IsVisible == true;

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer?.Stop();
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width; var h = Bounds.Height;
        if (w <= 2 || h <= 2) return;
        double s = Math.Min(w, h);
        double cx = w / 2, cy = h / 2 + s * 0.02;
        double r = s * 0.36 * (1 + (_breathe - 0.5) * 0.025);

        var p = Pal.Current;
        bool dark = p.IsDark;
        var bodyTop = _state == AdoState.Recording ? p.Sky : (_state == AdoState.Worried ? p.Butter : p.Pink);
        var bodyBottom = _state == AdoState.Recording ? p.Lavender : (_state == AdoState.Worried ? p.Coral : p.Lavender);
        var bodyBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.2, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0.8, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(bodyTop, 0), new GradientStop(bodyBottom, 1) },
        };
        var ink = new ImmutableSolidColorBrush(Color.Parse("#2A1240"));
        var blush = new ImmutableSolidColorBrush(Color.Parse("#FF5E9C"), 0.45);

        // Soft shadow under Ado.
        ctx.DrawEllipse(new ImmutableSolidColorBrush(Colors.Black, dark ? 0.28 : 0.12), null, new Point(cx, cy + r * 0.95), r * 0.8, r * 0.16);

        // Little feet.
        ctx.DrawEllipse(ink, null, new Point(cx - r * 0.38, cy + r * 0.92), r * 0.16, r * 0.09);
        ctx.DrawEllipse(ink, null, new Point(cx + r * 0.38, cy + r * 0.92), r * 0.16, r * 0.09);

        // Body blob.
        var body = new StreamGeometry();
        using (var g = body.Open())
        {
            // Slightly squished round blob with a tiny wobble on top.
            g.BeginFigure(new Point(cx, cy - r), true);
            g.CubicBezierTo(new Point(cx + r * 0.75, cy - r), new Point(cx + r * 1.06, cy - r * 0.45), new Point(cx + r * 1.02, cy + r * 0.1));
            g.CubicBezierTo(new Point(cx + r * 0.98, cy + r * 0.68), new Point(cx + r * 0.5, cy + r * 0.9), new Point(cx, cy + r * 0.9));
            g.CubicBezierTo(new Point(cx - r * 0.5, cy + r * 0.9), new Point(cx - r * 0.98, cy + r * 0.68), new Point(cx - r * 1.02, cy + r * 0.1));
            g.CubicBezierTo(new Point(cx - r * 1.06, cy - r * 0.45), new Point(cx - r * 0.75, cy - r), new Point(cx, cy - r));
            g.EndFigure(true);
        }
        ctx.DrawGeometry(bodyBrush, new Pen(new ImmutableSolidColorBrush(Colors.White, 0.35), s * 0.012), body);

        // Tiny tuft on top.
        ctx.DrawEllipse(new ImmutableSolidColorBrush(p.Pink), null, new Point(cx + r * 0.08, cy - r * 0.96), r * 0.12, r * 0.16);

        double ex = r * 0.36, ey = cy - r * 0.05;
        double eyeR = r * 0.14;
        var eye = new ImmutableSolidColorBrush(Color.Parse("#241436"));
        var shine = new ImmutableSolidColorBrush(Colors.White, 0.9);

        switch (_state)
        {
            case AdoState.Sleep:
                // closed eyes + little z's
                ctx.DrawGeometry(null, new Pen(eye, s * 0.022, lineCap: PenLineCap.Round), Arc(new Point(cx - ex - eyeR, ey), new Point(cx - ex + eyeR, ey), r * 0.08));
                ctx.DrawGeometry(null, new Pen(eye, s * 0.022, lineCap: PenLineCap.Round), Arc(new Point(cx + ex - eyeR, ey), new Point(cx + ex + eyeR, ey), r * 0.08));
                DrawText(ctx, "z", cx + r * 0.85, cy - r * 1.05, r * 0.34, new ImmutableSolidColorBrush(p.Lavender));
                DrawText(ctx, "z", cx + r * 1.1, cy - r * 1.35, r * 0.24, new ImmutableSolidColorBrush(p.Lavender, 0.7));
                break;
            case AdoState.Cheer:
                // happy closed eyes ^ ^
                ctx.DrawGeometry(null, new Pen(eye, s * 0.024, lineCap: PenLineCap.Round), Arc(new Point(cx - ex - eyeR, ey + eyeR * 0.3), new Point(cx - ex + eyeR, ey + eyeR * 0.3), -r * 0.12));
                ctx.DrawGeometry(null, new Pen(eye, s * 0.024, lineCap: PenLineCap.Round), Arc(new Point(cx + ex - eyeR, ey + eyeR * 0.3), new Point(cx + ex + eyeR, ey + eyeR * 0.3), -r * 0.12));
                // open smile
                ctx.DrawGeometry(new ImmutableSolidColorBrush(Color.Parse("#7A2050")), new Pen(eye, s * 0.018), Arc(new Point(cx - r * 0.2, cy + r * 0.36), new Point(cx + r * 0.2, cy + r * 0.36), r * 0.2, sweepPositive: false));
                break;
            default:
                ctx.DrawEllipse(eye, null, new Point(cx - ex, ey), eyeR, eyeR * 1.15);
                ctx.DrawEllipse(eye, null, new Point(cx + ex, ey), eyeR, eyeR * 1.15);
                ctx.DrawEllipse(shine, null, new Point(cx - ex - eyeR * 0.3, ey - eyeR * 0.35), eyeR * 0.38, eyeR * 0.38);
                ctx.DrawEllipse(shine, null, new Point(cx + ex - eyeR * 0.3, ey - eyeR * 0.35), eyeR * 0.38, eyeR * 0.38);
                if (_state == AdoState.Worried)
                {
                    // tilted brows + small frown
                    ctx.DrawGeometry(null, new Pen(eye, s * 0.02, lineCap: PenLineCap.Round), Line(new Point(cx - ex - eyeR, ey - eyeR * 1.9), new Point(cx - ex + eyeR * 0.8, ey - eyeR * 1.35)));
                    ctx.DrawGeometry(null, new Pen(eye, s * 0.02, lineCap: PenLineCap.Round), Line(new Point(cx + ex + eyeR, ey - eyeR * 1.9), new Point(cx + ex - eyeR * 0.8, ey - eyeR * 1.35)));
                    ctx.DrawGeometry(null, new Pen(eye, s * 0.022, lineCap: PenLineCap.Round), Arc(new Point(cx - r * 0.13, cy + r * 0.45), new Point(cx + r * 0.13, cy + r * 0.45), -r * 0.09));
                }
                else
                {
                    // small friendly smile
                    ctx.DrawGeometry(null, new Pen(eye, s * 0.022, lineCap: PenLineCap.Round), Arc(new Point(cx - r * 0.16, cy + r * 0.34), new Point(cx + r * 0.16, cy + r * 0.34), r * 0.11));
                    if (_state == AdoState.Recording)
                    {
                        // headphones: band + ear cups
                        var band = new Pen(new ImmutableSolidColorBrush(p.Cyan), s * 0.045, lineCap: PenLineCap.Round);
                        ctx.DrawGeometry(null, band, Arc(new Point(cx - r * 0.86, cy - r * 0.18), new Point(cx + r * 0.86, cy - r * 0.18), r * 1.06));
                        ctx.DrawEllipse(new ImmutableSolidColorBrush(p.Cyan), new Pen(ink, s * 0.015), new Point(cx - r * 0.92, cy + r * 0.04), r * 0.17, r * 0.28);
                        ctx.DrawEllipse(new ImmutableSolidColorBrush(p.Cyan), new Pen(ink, s * 0.015), new Point(cx + r * 0.92, cy + r * 0.04), r * 0.17, r * 0.28);
                    }
                }
                break;
        }

        // Blush cheeks.
        ctx.DrawEllipse(blush, null, new Point(cx - r * 0.62, cy + r * 0.26), r * 0.14, r * 0.085);
        ctx.DrawEllipse(blush, null, new Point(cx + r * 0.62, cy + r * 0.26), r * 0.14, r * 0.085);

        // Tiny scissors in Ado's hand (right side).
        if (_state != AdoState.Sleep)
        {
            double sx = cx + r * 1.02, sy = cy + r * 0.42;
            var blade = new Pen(new ImmutableSolidColorBrush(p.Text), s * 0.026, lineCap: PenLineCap.Round);
            double open = _state == AdoState.Cheer ? 0.55 : 0.22 + (_state == AdoState.Recording ? _breathe * 0.25 : 0);
            ctx.DrawGeometry(null, blade, Line(new Point(sx, sy), new Point(sx + r * 0.48 * Math.Cos(open), sy - r * 0.48 * Math.Sin(open))));
            ctx.DrawGeometry(null, blade, Line(new Point(sx, sy), new Point(sx + r * 0.48 * Math.Cos(-open), sy - r * 0.48 * Math.Sin(-open))));
            var handle = new Pen(new ImmutableSolidColorBrush(p.Cyan), s * 0.026);
            ctx.DrawEllipse(null, handle, new Point(sx - r * 0.14, sy - r * 0.08), r * 0.09, r * 0.09);
            ctx.DrawEllipse(null, handle, new Point(sx - r * 0.14, sy + r * 0.12), r * 0.09, r * 0.09);
        }

        // Cheer sparkles around Ado.
        if (_state == AdoState.Cheer)
        {
            Color[] cols = { p.Butter, p.Mint, p.Sky };
            for (int i = 0; i < 6; i++)
            {
                double ang = i * Math.PI / 3 + _frame * 0.12;
                double dist = r * (1.28 + 0.12 * Math.Sin(_frame * 0.5 + i));
                var pt = new Point(cx + Math.Cos(ang) * dist, cy + Math.Sin(ang) * dist * 0.8);
                double ss = s * (0.035 + 0.02 * ((i + _frame / 3) % 2));
                ctx.DrawEllipse(new ImmutableSolidColorBrush(cols[i % 3], 0.9), null, pt, ss, ss);
            }
        }
    }

    private void DrawText(DrawingContext ctx, string text, double x, double y, double size, IBrush brush)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);
        ctx.DrawText(ft, new Point(x, y));
    }

    private static StreamGeometry Arc(Point from, Point to, double bulge, bool sweepPositive = true)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(from, false);
            double mx = (from.X + to.X) / 2, my = (from.Y + to.Y) / 2 + bulge * (sweepPositive ? 1 : -1) * 0.8;
            c.QuadraticBezierTo(new Point(mx, my), to);
            c.EndFigure(false);
        }
        return g;
    }

    private static StreamGeometry Line(Point a, Point b)
    {
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(a, false); c.LineTo(b); c.EndFigure(false); }
        return g;
    }
}
