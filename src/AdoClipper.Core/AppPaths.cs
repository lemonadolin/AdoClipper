namespace AdoClipper.Core;

/// <summary>All folders AdoClipper uses. The data folder can be redirected with ADOCLIPPER_DATA (tests).</summary>
public sealed class AppPaths
{
    public string DataDir { get; }
    public string LogsDir => Path.Combine(DataDir, "logs");
    public string ThumbsDir => Path.Combine(DataDir, "thumbnails");
    public string SessionsDir => Path.Combine(DataDir, "sessions");
    public string BufferDir => Path.Combine(DataDir, "buffer");
    public string SettingsFile => Path.Combine(DataDir, "settings.json");
    public string LibraryFile => Path.Combine(DataDir, "library.json");
    public string TempDir => Path.Combine(DataDir, "temp");

    public AppPaths(string? dataDir = null)
    {
        var env = Environment.GetEnvironmentVariable("ADOCLIPPER_DATA");
        if (!string.IsNullOrWhiteSpace(dataDir)) DataDir = dataDir!;
        else if (!string.IsNullOrWhiteSpace(env)) DataDir = env!;
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(appData)) appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            DataDir = Path.Combine(appData, "AdoClipper");
        }
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(ThumbsDir);
        Directory.CreateDirectory(SessionsDir);
        Directory.CreateDirectory(TempDir);
        // FFmpeg work files go next to our other data (known to be reachable for the FFmpeg process).
        WorkDirs.Root = TempDir;
    }

    public static string DefaultClipsFolder
    {
        get
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (string.IsNullOrEmpty(videos)) videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
            return Path.Combine(videos, "AdoClipper");
        }
    }
}

/// <summary>Short-lived work folders for FFmpeg jobs. Kept under the app data folder so the FFmpeg process can always reach them.</summary>
public static class WorkDirs
{
    public static string Root { get; set; } = Path.Combine(Path.GetTempPath(), "adoclip_work");

    public static string Create(string prefix)
    {
        var dir = Path.Combine(Root, prefix + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
