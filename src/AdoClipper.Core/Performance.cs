using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace AdoClipper.Core;

public sealed record PerfSnapshot(DateTime At, double WorkingSetMB, double PrivateMB, double ManagedHeapMB, int ManagedThreads, int FfmpegProcesses, double BufferDiskMB, string EncoderName, string DiskFreeGB);

/// <summary>Live numbers for the Performance page. Cheap enough to call once a second.</summary>
public static class PerfSampler
{
    public static PerfSnapshot Take(string bufferDir, string encoderName, string diskPath)
    {
        double ws = 0, priv = 0, heap = 0; int threads = 0;
        try
        {
            using var p = Process.GetCurrentProcess();
            p.Refresh();
            ws = p.WorkingSet64 / 1048576.0;
            priv = p.PrivateMemorySize64 / 1048576.0;
            heap = GC.GetTotalMemory(false) / 1048576.0;
            threads = p.Threads.Count;
        }
        catch (Exception ex) { Log.Debug($"Perf sample: {ex.Message}"); }
        double buffer = 0;
        try { if (Directory.Exists(bufferDir)) buffer = Directory.EnumerateFiles(bufferDir, "*.mkv", SearchOption.AllDirectories).Sum(f => { try { return new FileInfo(f).Length; } catch { return 0; } }) / 1048576.0; }
        catch { }
        int ff = 0;
        try { ff = Process.GetProcessesByName("ffmpeg").Length; } catch { }
        double free = 0;
        try { free = DiskGuard.FreeGb(diskPath); } catch { }
        return new PerfSnapshot(DateTime.Now, Math.Round(ws, 1), Math.Round(priv, 1), Math.Round(heap, 1), threads, ff, Math.Round(buffer, 1), encoderName, $"{free:0.0} GB free");
    }

    /// <summary>Plain-language note for the Performance page.</summary>
    public static (string Text, int Level) Advice(PerfSnapshot s, bool recording, bool lowImpact)
    {
        double free = 0; try { free = double.Parse(s.DiskFreeGB.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture); } catch { }
        if (free < 1.5) return ("Disk space is getting low. AdoClipper will pause the buffer to keep your disk safe.", 2);
        if (s.WorkingSetMB > 600) return ("AdoClipper is using more memory than it should. Close the editor preview and reopen the app.", 1);
        if (s.FfmpegProcesses > 2 && !recording) return ("More helper jobs are running than expected. Consider turning on Low-impact mode.", 1);
        if (s.EncoderName.Contains("Software")) return ("Software encoding is in use. Your game may lose a few frames. Update your graphics driver for Quick Sync.", 1);
        return ("Your game is safe. AdoClipper is light and quiet.", 0);
    }
}

public static class DiskGuard
{
    public static double FreeGb(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return 0;
            var di = new DriveInfo(root);
            return di.AvailableFreeSpace / 1073741824.0;
        }
        catch { return 0; }
    }
}

public static class DiagnosticsService
{
    public static string Export(AppPaths paths, AppSettings settings, EncoderDetection? enc, string? destinationDir = null)
    {
        destinationDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AdoClipper-diagnostics");
        try { Directory.CreateDirectory(destinationDir); } catch { destinationDir = Path.Combine(paths.DataDir, "diagnostics"); Directory.CreateDirectory(destinationDir); }
        var zipPath = Path.Combine(destinationDir, $"AdoClipper-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        var sb = new StringBuilder();
        sb.AppendLine("AdoClipper diagnostics");
        sb.AppendLine($"Time: {DateTime.Now:O}");
        sb.AppendLine($"OS: {Environment.OSVersion} ({(OperatingSystem.IsWindows() ? "Windows" : Environment.OSVersion.Platform.ToString())})");
        sb.AppendLine($"Runtime: {Environment.Version} 64-bit={Environment.Is64BitProcess}");
        sb.AppendLine($"Machine: {Environment.MachineName}  CPUs: {Environment.ProcessorCount}  RAM: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1048576} MB");
        sb.AppendLine($"FFmpeg: {FfmpegLocator.FindDir() ?? "not found"}");
        sb.AppendLine($"Encoder: {enc?.DisplayName ?? "unknown"} (hardware={enc?.IsHardware})");
        if (enc != null) foreach (var c in enc.Checks) sb.AppendLine($"  Check {c.Name}: {(c.Works ? "ok" : "failed")} - {c.Detail}");
        sb.AppendLine($"Clips folder: {settings.EffectiveClipsFolder} (free {DiskGuard.FreeGb(settings.EffectiveClipsFolder):0.0} GB)");
        sb.AppendLine($"Data folder: {paths.DataDir}");
        var snap = PerfSampler.Take(paths.BufferDir, enc?.DisplayName ?? "unknown", settings.EffectiveClipsFolder);
        sb.AppendLine($"Memory: working set {snap.WorkingSetMB} MB, private {snap.PrivateMB} MB, managed heap {snap.ManagedHeapMB} MB");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("system-info.txt");
            using (var w = new StreamWriter(e.Open(), Encoding.UTF8)) w.Write(sb.ToString());
            foreach (var f in Log.Files(paths.LogsDir))
            {
                try { zip.CreateEntryFromFile(f, "logs/" + Path.GetFileName(f)); } catch { }
            }
        }
        return zipPath;
    }
}
