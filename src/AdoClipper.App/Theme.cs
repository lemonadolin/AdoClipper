using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace AdoClipper.App;

public sealed record Palette(
    string Key, string Label, bool IsDark,
    Color Bg, Color Panel, Color Panel2, Color Pink, Color PinkHover, Color Lavender, Color Mint, Color Sky,
    Color Butter, Color Coral, Color Text, Color Muted, Color Cyan, Color CyanHover, Color OnAccent);

public static class Pal
{
    public static readonly Palette PlumNight = new(
        "PlumNight", "Plum Night", true,
        Color.Parse("#1B1530"), Color.Parse("#2A2147"), Color.Parse("#362B5C"),
        Color.Parse("#FF7EB6"), Color.Parse("#FF9BC8"), Color.Parse("#B69CFF"), Color.Parse("#7CE7C0"), Color.Parse("#7DD3FC"),
        Color.Parse("#FFD88A"), Color.Parse("#FF8A8A"), Color.Parse("#FFF7FB"), Color.Parse("#B7A9DC"),
        Color.Parse("#62E6F5"), Color.Parse("#8FF0FB"), Color.Parse("#241436"));

    public static readonly Palette StrawberryMilk = new(
        "StrawberryMilk", "Strawberry Milk", false,
        Color.Parse("#FFF3F7"), Color.Parse("#FFFFFF"), Color.Parse("#FFE3EE"),
        Color.Parse("#F06AA6"), Color.Parse("#FF8DBB"), Color.Parse("#8E74D9"), Color.Parse("#2FA98A"), Color.Parse("#2F9BD1"),
        Color.Parse("#D9992E"), Color.Parse("#E35D5D"), Color.Parse("#3A1E38"), Color.Parse("#7A5A78"),
        Color.Parse("#179FC0"), Color.Parse("#2BB6D6"), Color.Parse("#2A0F22"));

    public static Palette Current { get; private set; } = PlumNight;

    public static Palette Get(string? key) => string.Equals(key, "StrawberryMilk", StringComparison.OrdinalIgnoreCase) ? StrawberryMilk : PlumNight;

    public static void Apply(Application app, string? themeKey)
    {
        var p = Get(themeKey);
        Current = p;
        var res = app.Resources;
        void Set(string key, Color c) => res[key] = new SolidColorBrush(c);
        Set("BgBrush", p.Bg); Set("PanelBrush", p.Panel); Set("Panel2Brush", p.Panel2);
        Set("PinkBrush", p.Pink); Set("PinkHoverBrush", p.PinkHover); Set("LavenderBrush", p.Lavender);
        Set("MintBrush", p.Mint); Set("SkyBrush", p.Sky); Set("ButterBrush", p.Butter); Set("CoralBrush", p.Coral);
        Set("TextBrush", p.Text); Set("MutedBrush", p.Muted); Set("CyanBrush", p.Cyan); Set("CyanHoverBrush", p.CyanHover);
        Set("OnAccentBrush", p.OnAccent);
        if (Application.Current != null) Application.Current.RequestedThemeVariant = p.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    public static SolidColorBrush Brush(Color c) => new(c);
    public static SolidColorBrush Brush(Color c, byte alpha) => new(Color.FromArgb(alpha, c.R, c.G, c.B));
}
