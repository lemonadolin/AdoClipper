using System.Text.Json;
using System.Text.Json.Serialization;

namespace AdoClipper.Core;

public sealed class ClipMetadata
{
    public string Game { get; set; } = "";
    public string Kind { get; set; } = "clip"; // clip | recording
    public double DurationSeconds { get; set; }
    public double RequestedSeconds { get; set; }
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
    public bool Favorite { get; set; }
    public List<string> Tags { get; set; } = new();
    public string Rating { get; set; } = "";
    public double SizeLimitMB { get; set; }
    public bool LimitApplied { get; set; }
    public bool LimitExempt { get; set; }
    public bool ReEncoded { get; set; }
    public bool Shortened { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public bool FullQuality { get; set; }
    public string? FullQualityCopy { get; set; }
    public string? RecoveredFromCrash { get; set; }
}

public static class ClipMeta
{
    public static string SidecarPath(string mediaPath)
    {
        var dir = Path.GetDirectoryName(mediaPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(mediaPath);
        return Path.Combine(dir, stem + ".adoclip.json");
    }

    public static void Write(string mediaPath, ClipMetadata meta)
    {
        try
        {
            File.WriteAllText(SidecarPath(mediaPath), JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } }));
        }
        catch (Exception ex) { Log.Warn($"Could not write clip details for {Path.GetFileName(mediaPath)}: {ex.Message}"); }
    }

    public static ClipMetadata? Read(string mediaPath)
    {
        try
        {
            var p = SidecarPath(mediaPath);
            if (!File.Exists(p)) return null;
            return JsonSerializer.Deserialize<ClipMetadata>(File.ReadAllText(p));
        }
        catch (Exception ex)
        {
            Log.Debug($"Sidecar unreadable for {Path.GetFileName(mediaPath)}: {ex.Message}");
            return null;
        }
    }
}

public sealed class ClipItem
{
    public string Path { get; set; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public long SizeBytes { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public double DurationSeconds { get; set; }
    public string Game { get; set; } = "";
    public bool Favorite { get; set; }
    public List<string> Tags { get; set; } = new();
    public string Kind { get; set; } = "clip";
    public string Rating { get; set; } = "";
    public bool LimitExempt { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string? ThumbnailPath { get; set; }
    public string DurationText => Naming.FormatDuration(DurationSeconds);
    public string SizeText => $"{SizeMath.BytesToMb(SizeBytes):0.0} MB";
    public string DateText => ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string DisplayName => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string ResolutionText => Width > 0 && Height > 0 ? $"{Height:0}p" : "";
}

public static class LibraryService
{
    private static readonly string[] Extensions = { ".mp4", ".mkv", ".mov", ".gif" };

    public static bool IsMediaFile(string path) => Extensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Scan folders for clips. Handles files that were moved or deleted outside the app.</summary>
    public static List<ClipItem> Scan(IEnumerable<string> folders, bool includeSubfolders = true)
    {
        var items = new List<ClipItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            IEnumerable<string> files;
            try
            {
                files = includeSubfolders
                    ? Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 })
                    : Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true });
            }
            catch (Exception ex) { Log.Warn($"Could not scan {folder}: {ex.Message}"); continue; }
            foreach (var f in files)
            {
                if (!IsMediaFile(f) || !seen.Add(f)) continue;
                try
                {
                    var fi = new FileInfo(f);
                    if (!fi.Exists) continue;
                    var meta = ClipMeta.Read(f);
                    double dur = meta?.DurationSeconds ?? 0;
                    int pw = meta?.Width ?? 0, ph = meta?.Height ?? 0;
                    if (meta == null && dur <= 0 && FfmpegLocator.Available)
                    {
                        // A clip moved in from outside has no sidecar: ask ffprobe once so the library still shows its length.
                        try
                        {
                            // Run on a worker thread: blocking the UI thread on an async probe that captures the UI context would deadlock.
                            var info = Task.Run(() => Ffprobe.ProbeAsync(f, 4000)).GetAwaiter().GetResult();
                            if (info != null) { dur = info.DurationSeconds; pw = info.Width; ph = info.Height; }
                        }
                        catch (Exception ex) { Log.Debug($"Probe failed for {Path.GetFileName(f)}: {ex.Message}"); }
                    }
                    items.Add(new ClipItem
                    {
                        Path = f, SizeBytes = fi.Length, ModifiedUtc = fi.LastWriteTimeUtc,
                        DurationSeconds = dur,
                        Game = meta?.Game ?? "", Favorite = meta?.Favorite ?? false, Tags = meta?.Tags?.ToList() ?? new List<string>(),
                        Kind = meta?.Kind ?? "clip", Rating = meta?.Rating ?? "", LimitExempt = meta?.LimitExempt ?? false,
                        Width = pw, Height = ph,
                    });
                }
                catch (Exception ex) { Log.Debug($"Skipping unreadable file {f}: {ex.Message}"); }
            }
        }
        return items;
    }

    public static List<ClipItem> ApplyFilter(IEnumerable<ClipItem> items, string? search, string kind, string sort, bool favoritesOnly)
    {
        var q = items.Where(i => kind == "all" || string.Equals(i.Kind, kind, StringComparison.OrdinalIgnoreCase));
        if (favoritesOnly) q = q.Where(i => i.Favorite);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(i => i.DisplayName.Contains(s, StringComparison.OrdinalIgnoreCase) || i.Game.Contains(s, StringComparison.OrdinalIgnoreCase) || i.Tags.Any(t => t.Contains(s, StringComparison.OrdinalIgnoreCase)));
        }
        q = sort switch
        {
            "oldest" => q.OrderBy(i => i.ModifiedUtc),
            "largest" => q.OrderByDescending(i => i.SizeBytes),
            "longest" => q.OrderByDescending(i => i.DurationSeconds),
            "name" => q.OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase),
            _ => q.OrderByDescending(i => i.ModifiedUtc),
        };
        return q.ToList();
    }
}

/// <summary>Lazily generates and caches small thumbnails. Oldest thumbnails are deleted when the cache cap is reached.</summary>
public sealed class ThumbnailService
{
    private readonly string _thumbsDir;
    private readonly long _capBytes;
    private readonly SemaphoreSlim _slots = new(2, 2); // at most 2 thumbnail jobs at once
    private readonly object _gate = new();

    public ThumbnailService(string thumbsDir, long capBytes)
    {
        _thumbsDir = thumbsDir;
        _capBytes = capBytes;
        Directory.CreateDirectory(thumbsDir);
    }

    public string CachePathFor(string videoPath)
    {
        var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(videoPath.ToLowerInvariant())))[..20];
        var stamp = File.Exists(videoPath) ? File.GetLastWriteTimeUtc(videoPath).Ticks : 0;
        return Path.Combine(_thumbsDir, $"{key}_{stamp}.jpg");
    }

    public async Task<string?> GetAsync(string videoPath, double durationSeconds, CancellationToken ct = default)
    {
        if (!File.Exists(videoPath)) return null;
        var target = CachePathFor(videoPath);
        if (File.Exists(target) && new FileInfo(target).Length > 0) return target;
        await _slots.WaitAsync(ct);
        try
        {
            if (File.Exists(target) && new FileInfo(target).Length > 0) return target;
            double at = durationSeconds > 2 ? Math.Min(1.0, durationSeconds * 0.2) : 0;
            var args = new[]
            {
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", at.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                "-i", videoPath, "-frames:v", "1", "-vf", "scale=480:-2:flags=bilinear", "-q:v", "7", "-threads", "2", target
            };
            var r = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 20_000, true, ct);
            if (!r.Ok || !File.Exists(target) || new FileInfo(target).Length == 0)
            {
                // Retry at the very first frame (some clips are shorter than the seek point).
                var args2 = new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", videoPath, "-frames:v", "1", "-vf", "scale=480:-2", "-q:v", "7", "-threads", "2", target };
                await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args2, 20_000, true, ct);
            }
            var ok = File.Exists(target) && new FileInfo(target).Length > 0;
            if (ok) EnforceCap();
            return ok ? target : null;
        }
        catch (Exception ex)
        {
            Log.Debug($"Thumbnail failed for {Path.GetFileName(videoPath)}: {ex.Message}");
            return null;
        }
        finally { _slots.Release(); }
    }

    public long CacheBytes()
    {
        try { return Directory.Exists(_thumbsDir) ? Directory.GetFiles(_thumbsDir, "*.jpg").Sum(f => new FileInfo(f).Length) : 0; }
        catch { return 0; }
    }

    private void EnforceCap()
    {
        lock (_gate)
        {
            try
            {
                var files = new DirectoryInfo(_thumbsDir).GetFiles("*.jpg").OrderBy(f => f.LastWriteTimeUtc).ToList();
                long total = files.Sum(f => f.Length);
                int i = 0;
                while (total > _capBytes && i < files.Count - 1)
                {
                    total -= files[i].Length;
                    try { files[i].Delete(); } catch { }
                    i++;
                }
            }
            catch (Exception ex) { Log.Debug($"Thumbnail cache cleanup: {ex.Message}"); }
        }
    }
}

/// <summary>Delete to the Recycle Bin on Windows so a mistake is always undoable.</summary>
public static class SafeDelete
{
    public static void File(string path, bool recycleBin)
    {
        if (!System.IO.File.Exists(path)) return;
        if (recycleBin && OperatingSystem.IsWindows())
        {
            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                return;
            }
            catch (Exception ex) { Log.Warn($"Recycle Bin delete failed, deleting normally: {ex.Message}"); }
        }
        System.IO.File.Delete(path);
    }
}
