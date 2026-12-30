using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AdoClipper.Core;

/// <summary>Finds ffmpeg and ffprobe next to the app, in tools\, or wherever the ADOCLIPPER_FFMPEG_DIR points.</summary>
public static class FfmpegLocator
{
    private static string? _dir;
    public static bool IsWindows => OperatingSystem.IsWindows();

    public static string? FindDir()
    {
        if (_dir != null) return _dir;
        var env = Environment.GetEnvironmentVariable("ADOCLIPPER_FFMPEG_DIR");
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env!);
        var baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "ffmpeg"));
        candidates.Add(Path.Combine(baseDir, "tools"));
        candidates.Add(Path.Combine(baseDir, "tools", "ffmpeg"));
        candidates.Add(Path.Combine(baseDir, "..", "ffmpeg"));
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        foreach (var c in candidates)
        {
            try
            {
                if (File.Exists(Path.Combine(c, Exe("ffmpeg"))) && File.Exists(Path.Combine(c, Exe("ffprobe"))))
                {
                    _dir = c;
                    return _dir;
                }
            }
            catch { /* skip bad PATH entry */ }
        }
        return null;
    }

    public static string Ffmpeg => Path.Combine(FindDir() ?? "", Exe("ffmpeg"));
    public static string Ffprobe => Path.Combine(FindDir() ?? "", Exe("ffprobe"));
    public static bool Available => FindDir() != null;
    private static string Exe(string name) => IsWindows ? name + ".exe" : name;

    public static void ResetCache() => _dir = null;
}

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut = false)
{
    public bool Ok => ExitCode == 0 && !TimedOut;
    public string LastErrorLines => string.Join(" | ", StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(3).Select(l => l.Trim()));
}

public static class ProcessRunner
{
    public static ProcessStartInfo Info(string exe, IEnumerable<string> args, bool redirect = true)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
            RedirectStandardInput = false,
        };
        if (redirect)
        {
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.StandardOutputEncoding = Encoding.UTF8;
        }
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Start a process at below-normal priority so the game stays smooth.</summary>
    public static Process? TryStart(string exe, IEnumerable<string> args, bool lowPriority = true)
    {
        try
        {
            var p = Process.Start(Info(exe, args, redirect: false));
            if (p != null && lowPriority) LowerPriority(p);
            return p;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not start {Path.GetFileName(exe)}", ex);
            return null;
        }
    }

    public static void LowerPriority(Process p)
    {
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) { Log.Debug($"Could not lower process priority: {ex.Message}"); }
    }

    public static async Task<ProcessResult> RunAsync(string exe, IEnumerable<string> args, int timeoutMs = 60_000,
        bool lowPriority = true, CancellationToken ct = default, string? stdin = null)
    {
        if (!File.Exists(exe))
            return new ProcessResult(-1, "", $"Program not found: {exe}");
        var psi = Info(exe, args);
        using var p = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
        try
        {
            p.Start();
            if (lowPriority) LowerPriority(p);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (stdin != null)
            {
                await p.StandardInput.WriteAsync(stdin);
                p.StandardInput.Close();
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            bool exited;
            try { await p.WaitForExitAsync(cts.Token); exited = true; }
            catch (OperationCanceledException) { exited = false; }
            if (!exited)
            {
                try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return new ProcessResult(-2, stdout.ToString(), stderr.ToString(), TimedOut: true);
            }
            p.WaitForExit(); // flush async output
            return new ProcessResult(p.ExitCode, stdout.ToString(), stderr.ToString());
        }
        catch (Exception ex)
        {
            return new ProcessResult(-1, stdout.ToString(), stderr.ToString() + "\n" + ex.Message);
        }
    }

    public static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
}

public static class Ffmpeg
{
    public static Task<ProcessResult> RunAsync(IEnumerable<string> args, int timeoutMs = 120_000, CancellationToken ct = default)
        => ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, timeoutMs, true, ct);

    public static async Task<ProcessResult> RunEnsuringDirAsync(IEnumerable<string> args, int timeoutMs = 120_000, CancellationToken ct = default)
    {
        var r = await RunAsync(args, timeoutMs, ct);
        if (!r.Ok) Log.Warn($"ffmpeg failed ({r.ExitCode}): {r.LastErrorLines}");
        return r;
    }

    public static long FileSize(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;
}

public sealed record MediaInfo(double DurationSeconds, long SizeBytes, int Width, int Height, double Fps, bool HasVideo, bool HasAudio, string VideoCodec, string AudioCodec);

public static class Ffprobe
{
    public static async Task<MediaInfo?> ProbeAsync(string path, int timeoutMs = 20_000)
    {
        if (!File.Exists(path)) return null;
        var args = new[]
        {
            "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path
        };
        var r = await ProcessRunner.RunAsync(FfmpegLocator.Ffprobe, args, timeoutMs, true);
        if (!r.Ok || string.IsNullOrWhiteSpace(r.StdOut)) return null;
        try
        {
            using var doc = JsonDocument.Parse(r.StdOut);
            var root = doc.RootElement;
            double dur = 0; long size = new FileInfo(path).Length;
            if (root.TryGetProperty("format", out var fmt))
            {
                if (fmt.TryGetProperty("duration", out var d) && double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv)) dur = dv;
                if (fmt.TryGetProperty("size", out var s) && long.TryParse(s.GetString(), out var sv)) size = sv;
            }
            int w = 0, h = 0; double fps = 0; bool hasV = false, hasA = false; string vc = "", ac = "";
            if (root.TryGetProperty("streams", out var streams))
            {
                foreach (var st in streams.EnumerateArray())
                {
                    var type = st.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                    if (type == "video" && !hasV)
                    {
                        hasV = true;
                        vc = st.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "" : "";
                        if (st.TryGetProperty("width", out var wv)) w = wv.GetInt32();
                        if (st.TryGetProperty("height", out var hv)) h = hv.GetInt32();
                        if (st.TryGetProperty("avg_frame_rate", out var fr) || st.TryGetProperty("r_frame_rate", out fr))
                        {
                            var s = fr.GetString() ?? "0/1";
                            var parts = s.Split('/');
                            if (parts.Length == 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) && den > 0
                                && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) fps = num / den;
                        }
                        // cover art is a video stream with disposition attached_pic: skip it
                        if (st.TryGetProperty("disposition", out var disp) && disp.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1) { hasV = false; w = 0; h = 0; fps = 0; }
                    }
                    else if (type == "audio" && !hasA)
                    {
                        hasA = true;
                        ac = st.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "" : "";
                    }
                }
            }
            return new MediaInfo(dur, size, w, h, fps, hasV, hasA, vc, ac);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read media info of {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    public static async Task<double> DurationAsync(string path)
    {
        var info = await ProbeAsync(path);
        return info?.DurationSeconds ?? 0;
    }
}
