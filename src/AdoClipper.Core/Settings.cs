using System.Text.Json;
using System.Text.Json.Serialization;

namespace AdoClipper.Core;

public enum AppMode { Clip, Record }

public enum SubfolderMode { None, ByDate, ByGame }

public enum RecordLimitStrategy { Split, Stop, Compress }

public sealed class HotkeySettings
{
    public string SaveClip { get; set; } = "F8";
    public string SaveClip2Min { get; set; } = "F10";
    public string SaveClip5Min { get; set; } = "F11";
    public string GrabMore { get; set; } = "F9";
    public string ToggleRecord { get; set; } = "F7";
    public string Bookmark { get; set; } = "F6";
    public string Screenshot { get; set; } = "";
    public string MuteMic { get; set; } = "";
    /// <summary>When false (default) the key press still reaches the game.</summary>
    public bool BlockKeys { get; set; }
}

public sealed class ClipSettings
{
    public int SaveDurationSeconds { get; set; } = 30;
    public int GrabMoreSeconds { get; set; } = 30;
    public int MaxClipSeconds { get; set; } = 300;
    public double SizeLimitMB { get; set; } = 25;
    public bool SizeLimitEnabled { get; set; } = true;
    public QualityPriority Priority { get; set; } = QualityPriority.Balanced;
    public bool BufferOnDisk { get; set; } = true;
    public int RamBufferCapMB { get; set; } = 512;
    public int SegmentSeconds { get; set; } = 2;
    public int ExtraHistorySeconds { get; set; } = 30;
    public bool KeepFullQualityCopy { get; set; } = false;
} 

public sealed class RecordSettings
{
    public bool SizeLimitEnabled { get; set; } = false;
    public double SizeLimitMB { get; set; } = 25;
    public RecordLimitStrategy LimitStrategy { get; set; } = RecordLimitStrategy.Split;
    public int CountdownSeconds { get; set; } = 0;
    public bool RecordSystemAudio { get; set; } = true;
    public bool RecordMicrophone { get; set; } = false;
    public string MicrophoneDevice { get; set; } = "";
    public string LoopbackDevice { get; set; } = "";
    public string MicrophoneDeviceFallback { get; set; } = "";
    public bool ShowCursor { get; set; } = true;
    public bool ClickHighlights { get; set; } = false;
    public bool WebcamEnabled { get; set; } = false;
    public string WebcamDevice { get; set; } = "";
    public bool BothMode { get; set; } = false;
    public string CaptureTarget { get; set; } = "FullScreen"; // FullScreen | Region | Window
    public string Region { get; set; } = "0,0,1280,720";
    public string WindowTitle { get; set; } = "";
    public int Fps { get; set; } = 30;
}

public sealed class AppearanceSettings
{
    public string Theme { get; set; } = "PlumNight"; // PlumNight | StrawberryMilk
    public bool Animations { get; set; } = true;
    public bool AdoEnabled { get; set; } = true;
    public bool AdoIdleBreathing { get; set; } = false; // off by default: saves CPU
    public string AccentColor { get; set; } = "#FF7EB6";
}

public sealed class PerformanceSettings
{
    public bool LowImpact { get; set; } = false;
    public int FfmpegThreads { get; set; } = 2;
    public int ClipFps { get; set; } = 30;
    public bool BelowNormalPriority { get; set; } = true;
    public double MinFreeDiskGB { get; set; } = 2;
    public int ThumbnailCapMB { get; set; } = 200;
    public bool LazyThumbnails { get; set; } = true;
    public bool PauseClipOnBattery { get; set; } = false;
}

public sealed class GameProfile
{
    public string Game { get; set; } = "";
    public int? SaveDurationSeconds { get; set; }
    public double? SizeLimitMB { get; set; }
    public QualityPriority? Priority { get; set; }
}

public sealed class AppSettings
{
    public int Version { get; set; } = 2;
    public string Mode { get; set; } = "Clip";
    public string ClipsFolder { get; set; } = "";
    public string RecordingsFolder { get; set; } = "";
    public SubfolderMode Subfolders { get; set; } = SubfolderMode.None;
    public string FileNameTemplate { get; set; } = "{game}_{date}_{time}_{duration}";
    public double StorageCapGB { get; set; } = 0; // 0 = off (default)
    public bool AutoDeleteOldClips { get; set; } = false;
    public bool RecycleDeletedFiles { get; set; } = true;
    public bool WizardDone { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimized { get; set; } = false;
    public bool CloseToTray { get; set; } = true;
    public bool SaveSound { get; set; } = true;
    public bool SaveToast { get; set; } = true;
    public bool RewindPeekEnabled { get; set; } = true;
    public string Encoder { get; set; } = "auto"; // auto | qsv | nvenc | amf | libx264
    public string ActiveGame { get; set; } = "";

    public HotkeySettings Hotkeys { get; set; } = new();
    public ClipSettings Clip { get; set; } = new();
    public RecordSettings Record { get; set; } = new();
    public AppearanceSettings Appearance { get; set; } = new();
    public PerformanceSettings Performance { get; set; } = new();
    public List<GameProfile> GameProfiles { get; set; } = new();

    public AppMode ModeEnum
    {
        get => string.Equals(Mode, "Record", StringComparison.OrdinalIgnoreCase) ? AppMode.Record : AppMode.Clip;
        set => Mode = value.ToString();
    }

    public string EffectiveClipsFolder => string.IsNullOrWhiteSpace(ClipsFolder) ? AppPaths.DefaultClipsFolder : ClipsFolder;
    public string EffectiveRecordingsFolder => string.IsNullOrWhiteSpace(RecordingsFolder) ? EffectiveClipsFolder : RecordingsFolder;

    /// <summary>The longest buffer window needed: longest save + extra history, never over 6 minutes.</summary>
    [JsonIgnore]
    public int ClipWindowSeconds => Math.Min(360, Math.Max(MaxSaveSeconds(), Clip.SaveDurationSeconds) + Math.Max(0, Clip.ExtraHistorySeconds));

    public int MaxSaveSeconds() => Math.Min(300, Math.Max(5, Clip.MaxClipSeconds));

    /// <summary>Bring every value into a safe range. Never throws.</summary>
    public AppSettings Normalize()
    {
        var d = new AppSettings();
        if (Version < 1) Version = 2;
        Clip ??= new ClipSettings();
        Record ??= new RecordSettings();
        Hotkeys ??= new HotkeySettings();
        Appearance ??= new AppearanceSettings();
        Performance ??= new PerformanceSettings();
        GameProfiles ??= new List<GameProfile>();

        Clip.SaveDurationSeconds = Math.Clamp(Clip.SaveDurationSeconds, 5, 300);
        Clip.GrabMoreSeconds = Math.Clamp(Clip.GrabMoreSeconds, 5, 120);
        Clip.MaxClipSeconds = Math.Clamp(Clip.MaxClipSeconds, 5, 300);
        if (Clip.SizeLimitMB <= 0) Clip.SizeLimitMB = d.Clip.SizeLimitMB;
        Clip.SizeLimitMB = Math.Clamp(Clip.SizeLimitMB, 0.05, 10_000);
        Clip.RamBufferCapMB = Math.Clamp(Clip.RamBufferCapMB, 64, 2048);
        Clip.SegmentSeconds = Math.Clamp(Clip.SegmentSeconds, 1, 10);
        Clip.ExtraHistorySeconds = Math.Clamp(Clip.ExtraHistorySeconds, 0, 60);
        if (Record.SizeLimitMB <= 0) Record.SizeLimitMB = d.Record.SizeLimitMB;
        Record.SizeLimitMB = Math.Clamp(Record.SizeLimitMB, 1, 100_000);
        Record.Fps = Math.Clamp(Record.Fps, 10, 60);
        Performance.FfmpegThreads = Math.Clamp(Performance.FfmpegThreads, 1, 16);
        Performance.ClipFps = Math.Clamp(Performance.ClipFps, 10, 60);
        Performance.ThumbnailCapMB = Math.Clamp(Performance.ThumbnailCapMB, 10, 5000);
        Performance.MinFreeDiskGB = Math.Clamp(Performance.MinFreeDiskGB, 0.1, 1000);
        if (string.IsNullOrWhiteSpace(FileNameTemplate)) FileNameTemplate = d.FileNameTemplate;
        if (string.IsNullOrWhiteSpace(ClipsFolder)) ClipsFolder = AppPaths.DefaultClipsFolder;
        if (string.IsNullOrWhiteSpace(RecordingsFolder)) RecordingsFolder = ClipsFolder;
        if (string.IsNullOrWhiteSpace(Appearance.Theme)) Appearance.Theme = "PlumNight";
        if (string.IsNullOrWhiteSpace(Appearance.AccentColor)) Appearance.AccentColor = "#FF7EB6";
        if (string.IsNullOrWhiteSpace(Mode)) Mode = "Clip";
        if (string.IsNullOrWhiteSpace(Encoder)) Encoder = "auto";
        if (Subfolders != SubfolderMode.None && !Enum.IsDefined(Subfolders)) Subfolders = SubfolderMode.None;
        if (!Enum.IsDefined(Record.LimitStrategy)) Record.LimitStrategy = RecordLimitStrategy.Split;
        if (!Enum.IsDefined(Clip.Priority)) Clip.Priority = QualityPriority.Balanced;
        Hotkeys.SaveClip ??= "F8"; Hotkeys.SaveClip2Min ??= "F10"; Hotkeys.SaveClip5Min ??= "F11";
        Hotkeys.GrabMore ??= "F9"; Hotkeys.ToggleRecord ??= "F7"; Hotkeys.Bookmark ??= "F6";
        Hotkeys.Screenshot ??= ""; Hotkeys.MuteMic ??= "";
        return this;
    }

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!.Normalize();
}

public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _file;
    public string FilePath => _file;
    public bool LastLoadWasRecovered { get; private set; }
    public string? LastLoadProblem { get; private set; }

    public SettingsStore(string file) => _file = file;

    public AppSettings Load()
    {
        LastLoadWasRecovered = false;
        LastLoadProblem = null;
        try
        {
            if (!File.Exists(_file)) return new AppSettings().Normalize();
            var text = File.ReadAllText(_file);
            var s = JsonSerializer.Deserialize<AppSettings>(text, JsonOptions);
            if (s == null) throw new JsonException("Settings file was empty.");
            return s.Normalize();
        }
        catch (Exception ex)
        {
            // Keep the broken file for the user, then fall back to safe defaults.
            LastLoadWasRecovered = true;
            LastLoadProblem = ex.Message;
            try
            {
                if (File.Exists(_file)) File.Copy(_file, _file + ".broken", true);
            }
            catch (Exception copyEx) { Log.Warn($"Could not keep a copy of the broken settings file: {copyEx.Message}"); }
            Log.Warn($"Settings were unreadable ({ex.Message}). Safe defaults are used. The old file is kept as settings.json.broken.");
            return new AppSettings().Normalize();
        }
    }

    /// <summary>Atomic save: write a temp file, then swap it in.</summary>
    public void Save(AppSettings settings)
    {
        settings.Normalize();
        var dir = Path.GetDirectoryName(_file)!;
        Directory.CreateDirectory(dir);
        var tmp = _file + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tmp, json);
        if (File.Exists(_file))
        {
            try { File.Replace(tmp, _file, null); }
            catch (PlatformNotSupportedException) { File.Move(tmp, _file, true); }
            catch (IOException) { File.Move(tmp, _file, true); }
        }
        else File.Move(tmp, _file);
    }
}
