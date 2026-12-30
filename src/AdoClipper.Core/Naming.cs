using System.Globalization;
using System.Text;

namespace AdoClipper.Core;

public static class Naming
{
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).Distinct().ToArray();
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"
    };

    public static string SanitizeFileName(string name, string replacement = "_")
    {
        if (string.IsNullOrEmpty(name)) return "clip";
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsControl(ch) || Invalid.Contains(ch)) sb.Append(replacement);
            else sb.Append(ch);
        }
        var result = sb.ToString().Trim().TrimEnd('.', ' ');
        if (result.Length == 0) result = "clip";
        var stem = result.Split('.')[0];
        if (Reserved.Contains(stem)) result = "_" + result;
        if (result.Length > 150) result = result[..150].TrimEnd('.', ' ');
        return result;
    }

    public static string SanitizeFolderName(string name) => SanitizeFileName(name, "_").Replace("..", "_");

    public static string FormatDuration(double seconds)
    {
        int s = (int)Math.Round(seconds);
        if (s < 60) return s + "s";
        if (s < 3600) return $"{s / 60}m{s % 60:00}s";
        return $"{s / 3600}h{(s % 3600) / 60:00}m";
    }

    public static string BuildFileName(string template, string game, DateTime when, double durationSeconds, string extension)
    {
        var t = string.IsNullOrWhiteSpace(template) ? "{game}_{date}_{time}_{duration}" : template;
        game = string.IsNullOrWhiteSpace(game) ? "Game" : game;
        var name = t
            .Replace("{game}", game, StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", when.ToString("HH-mm-ss", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{duration}", Naming.FormatDuration(durationSeconds), StringComparison.OrdinalIgnoreCase)
            .Replace("{title}", "Clip", StringComparison.OrdinalIgnoreCase);
        name = SanitizeFileName(name);
        var ext = extension.StartsWith('.') ? extension : "." + extension;
        if (!name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) name += ext;
        return name;
    }

    /// <summary>Never overwrite an existing file: adds (2), (3), ... when needed.</summary>
    public static string UniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int i = 2; i < 100_000; i++)
        {
            path = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
        return Path.Combine(folder, $"{stem}_{DateTime.UtcNow.Ticks}{ext}");
    }

    /// <summary>Pick the output folder. Falls back to a safe folder when the chosen one is missing or not writable.</summary>
    public static (string Folder, string? Warning) ResolveFolder(string requested, SubfolderMode sub, string game, DateTime when)
    {
        string root = string.IsNullOrWhiteSpace(requested) ? AppPaths.DefaultClipsFolder : requested;
        if (sub == SubfolderMode.ByDate) root = Path.Combine(root, when.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        else if (sub == SubfolderMode.ByGame) root = Path.Combine(root, SanitizeFolderName(string.IsNullOrWhiteSpace(game) ? "Game" : game));
        try
        {
            Directory.CreateDirectory(root);
            return (root, null);
        }
        catch (Exception ex)
        {
            Log.Warn($"Save folder '{root}' is not usable ({ex.Message}). Using the fallback folder.");
            var fallback = AppPaths.DefaultClipsFolder;
            try { Directory.CreateDirectory(fallback); } catch (Exception ex2) { Log.Error($"Fallback folder failed too: {ex2.Message}"); }
            return (fallback, $"The folder \"{root}\" could not be used ({ex.Message}). Saved to \"{fallback}\" instead.");
        }
    }
}
