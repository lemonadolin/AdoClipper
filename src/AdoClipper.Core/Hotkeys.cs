using System.Runtime.InteropServices;

namespace AdoClipper.Core;

/// <summary>Key names used in settings are plain names: F8, Space, Up, XButton1, NumPad0, A, ...</summary>
public static class HotkeyNames
{
    private static readonly Dictionary<string, int> Map = Build();

    private static Dictionary<string, int> Build()
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i <= 24; i++) d["F" + i] = 0x6F + i; // VK_F1 = 0x70
        d["Backspace"] = 0x08; d["Tab"] = 0x09; d["Enter"] = 0x0D; d["Pause"] = 0x13; d["CapsLock"] = 0x14;
        d["Escape"] = 0x1B; d["Space"] = 0x20; d["PageUp"] = 0x21; d["PageDown"] = 0x22; d["End"] = 0x23; d["Home"] = 0x24;
        d["Left"] = 0x25; d["Up"] = 0x26; d["Right"] = 0x27; d["Down"] = 0x28;
        d["PrintScreen"] = 0x2C; d["Insert"] = 0x2D; d["Delete"] = 0x2E;
        for (char c = 'A'; c <= 'Z'; c++) d[c.ToString()] = c;
        for (char c = '0'; c <= '9'; c++) d[c.ToString()] = c;
        d["NumPad0"] = 0x60; d["NumPad1"] = 0x61; d["NumPad2"] = 0x62; d["NumPad3"] = 0x63; d["NumPad4"] = 0x64;
        d["NumPad5"] = 0x65; d["NumPad6"] = 0x66; d["NumPad7"] = 0x67; d["NumPad8"] = 0x68; d["NumPad9"] = 0x69;
        d["Multiply"] = 0x6A; d["Add"] = 0x6B; d["Subtract"] = 0x6D; d["Decimal"] = 0x6E; d["Divide"] = 0x6F;
        d["NumLock"] = 0x90; d["ScrollLock"] = 0x91; d["Semicolon"] = 0xBA; d["Plus"] = 0xBB; d["Comma"] = 0xBC; d["Minus"] = 0xBD;
        d["Period"] = 0xBE; d["Slash"] = 0xBF; d["Tilde"] = 0xC0; d["OpenBracket"] = 0xDB; d["Backslash"] = 0xDC; d["CloseBracket"] = 0xDD; d["Quote"] = 0xDE;
        d["XButton1"] = 0x05; d["XButton2"] = 0x06; d["MiddleMouse"] = 0x04;
        return d;
    }

    public static IEnumerable<string> All => Map.Keys.OrderBy(k => k);

    public static bool IsValid(string? name) => !string.IsNullOrWhiteSpace(name) && Map.ContainsKey(name.Trim());

    public static int? ToVk(string? name) => IsValid(name) ? Map[name!.Trim()] : null;

    public static string Display(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Not set";
        return name switch { "XButton1" => "Mouse 4", "XButton2" => "Mouse 5", "MiddleMouse" => "Middle mouse", _ => name };
    }

    /// <summary>Keys that games often use. Allowed, but the user gets a friendly warning.</summary>
    public static bool IsRiskyInGames(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var n = name.Trim();
        return n is "W" or "A" or "S" or "D" or "Space" or "Left" or "Right" or "Up" or "Down" or "Q" or "E" or "R" or "Tab" or "Shift" or "Control" or "Escape" or "Enter";
    }
}

public enum HotkeyAction { SaveClip, SaveClip2Min, SaveClip5Min, GrabMore, ToggleRecord, Bookmark, Screenshot, MuteMic }

/// <summary>
/// Global hotkeys. On Windows this polls GetAsyncKeyState, which observes any single key (including mouse side buttons)
/// without blocking keys from reaching the game and without installing hooks. Holding a key triggers only once.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private readonly Dictionary<HotkeyAction, int> _bindings = new();
    private readonly Dictionary<int, bool> _wasDown = new();
    private readonly Dictionary<HotkeyAction, DateTime> _lastFire = new();
    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();
    public bool BlockKeys { get; set; }
    public event Action<HotkeyAction>? Pressed;
    public event Action<string>? Warning;
    public bool Supported => OperatingSystem.IsWindows();
    public int PollIntervalMs { get; set; } = 30;

    public HotkeyService()
    {
        _timer = new System.Threading.Timer(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Configure(HotkeySettings h)
    {
        lock (_gate)
        {
            _bindings.Clear();
            Add(HotkeyAction.SaveClip, h.SaveClip);
            Add(HotkeyAction.SaveClip2Min, h.SaveClip2Min);
            Add(HotkeyAction.SaveClip5Min, h.SaveClip5Min);
            Add(HotkeyAction.GrabMore, h.GrabMore);
            Add(HotkeyAction.ToggleRecord, h.ToggleRecord);
            Add(HotkeyAction.Bookmark, h.Bookmark);
            Add(HotkeyAction.Screenshot, h.Screenshot);
            Add(HotkeyAction.MuteMic, h.MuteMic);
            _wasDown.Clear();
            BlockKeys = h.BlockKeys;
        }
    }

    private void Add(HotkeyAction action, string? key)
    {
        var vk = HotkeyNames.ToVk(key);
        if (vk != null) _bindings[action] = vk.Value;
        if (HotkeyNames.IsRiskyInGames(key)) Warning?.Invoke($"\"{key}\" is a key many games use. It still works, but the game will also see it.");
    }

    public void Start(int pollMs = 30)
    {
        PollIntervalMs = pollMs;
        _timer.Change(pollMs, pollMs);
    }

    public void Stop() => _timer.Change(Timeout.Infinite, Timeout.Infinite);

    /// <summary>One poll step. Public so tests can drive it with a fake key state function.</summary>
    public void PollStep(Func<int, bool> isDown, DateTime? now = null)
    {
        var t = now ?? DateTime.UtcNow;
        List<(HotkeyAction Action, int Vk)> snapshot;
        lock (_gate) snapshot = _bindings.Select(kv => (kv.Key, kv.Value)).ToList();
        foreach (var (action, vk) in snapshot)
        {
            bool down = isDown(vk);
            bool was = _wasDown.TryGetValue(vk, out var w) && w;
            if (down && !was)
            {
                // Ignore key repeat / accidental double fire within 250 ms.
                if (_lastFire.TryGetValue(action, out var last) && (t - last).TotalMilliseconds < 250) { _wasDown[vk] = true; continue; }
                _lastFire[action] = t;
                try { Pressed?.Invoke(action); } catch (Exception ex) { Log.Error($"Hotkey handler for {action} failed", ex); }
            }
            _wasDown[vk] = down;
        }
    }

    private void Poll()
    {
        if (!Supported) return;
        try
        {
            PollStep(vk => (GetAsyncKeyState(vk) & 0x8000) != 0);
        }
        catch (Exception ex) { Log.Error("Hotkey poll failed", ex); }
    }

    public void Dispose()
    {
        try { _timer.Change(Timeout.Infinite, Timeout.Infinite); _timer.Dispose(); } catch { }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}

public sealed record HotkeyTestResult(string Key, bool Seen, string Message);
