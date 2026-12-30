using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using AdoClipper.Core;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AdoClipper.Tests;

public static class T
{
    public static readonly string Root = Path.Combine(Path.GetTempPath(), "adoclipper-tests");
    // Set ADOCLIPPER_TEST_FFMPEG to the folder that holds ffmpeg and ffprobe. If it is not set, the folder with
    // ffmpeg is taken from PATH.
    public static string FfmpegDir
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("ADOCLIPPER_TEST_FFMPEG");
            if (!string.IsNullOrWhiteSpace(env)) return env;
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
                if (dir.Length > 0 && File.Exists(Path.Combine(dir, "ffprobe"))) return dir;
            return "ffmpeg";
        }
    }

    // Finds assets/fonts/Quicksand-Bold.ttf: first from this source file's folder (works for out-of-tree builds),
    // then by walking up from the test binaries and from the current folder.
    public static string FontFile
    {
        get
        {
            var starts = new List<string> { Path.GetDirectoryName(ThisFile()) ?? "", AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
            foreach (var start in starts)
            {
                if (start.Length == 0) continue;
                var dir = new DirectoryInfo(start);
                for (int i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
                {
                    var p = Path.Combine(dir.FullName, "assets", "fonts", "Quicksand-Bold.ttf");
                    if (File.Exists(p)) return p;
                }
            }
            return Path.Combine("assets", "fonts", "Quicksand-Bold.ttf");
        }
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("ADOCLIPPER_FFMPEG_DIR", FfmpegDir);
        FfmpegLocator.ResetCache();
        Directory.CreateDirectory(Root);
        Log.Init(Path.Combine(Root, "logs"));
    }

    public static string NewDir(string name)
    {
        var d = Path.Combine(Root, name + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    public static string EscapeFilterPath(string p) => p.Replace("\\", "/").Replace(":", "\\:");

    /// <summary>Make a test video quickly (not real time). Visible running timestamp; optional high-motion noise.</summary>
    public static async Task<string> MakeFootage(string dir, string name, double seconds, int w = 640, int h = 360, int fps = 30, bool audio = true, bool noise = true, int crf = 23)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        var vf = $"drawtext=fontfile='{EscapeFilterPath(FontFile)}':text='%{{pts\\:hms}}':x=20:y=20:fontsize=28:fontcolor=white:box=1:boxcolor=black@0.55:boxborderw=6";
        if (noise) vf += ",noise=alls=55:allf=t+u";
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "lavfi", "-i", $"testsrc2=size={w}x{h}:rate={fps}" };
        if (audio) args.AddRange(new[] { "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000" });
        args.AddRange(new[] { "-t", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-vf", vf, "-c:v", "libx264", "-preset", "ultrafast", "-g", "30", "-crf", crf.ToString(), "-pix_fmt", "yuv420p" });
        if (audio) args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k", "-ar", "48000" });
        args.Add(path);
        var r = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 600_000);
        if (!r.Ok) throw new Exception("MakeFootage failed: " + r.LastErrorLines);
        return path;
    }

    public static double Dur(string path)
    {
        var info = Ffprobe.ProbeAsync(path).GetAwaiter().GetResult();
        return info?.DurationSeconds ?? 0;
    }

    public static MediaInfo Info(string path) => Ffprobe.ProbeAsync(path).GetAwaiter().GetResult() ?? throw new Exception("probe failed " + path);

    public static string Sha(string path)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    /// <summary>SSIM between the first frame of video A and an image B (both scaled to 160x90).</summary>
    public static async Task<double> FirstFrameSsim(string video, string image)
    {
        var r = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, new[]
        {
            "-hide_banner", "-nostdin", "-i", video, "-i", image, "-filter_complex",
            "[0:v]scale=160:90,format=yuv420p[a];[1:v]scale=160:90,format=yuv420p[b];[a][b]ssim", "-frames:v", "1", "-f", "null", "-"
        }, 60_000);
        var m = System.Text.RegularExpressions.Regex.Match(r.StdErr, @"All:([0-9.]+)");
        return m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }

    public static AppPaths NewPaths(string name) => new(NewDir(name));

    public static AppSettings FakeSettings(AppPaths paths, double clipSeconds = 6)
    {
        var s = new AppSettings().Normalize();
        s.ClipsFolder = Path.Combine(paths.DataDir, "clips");
        s.RecordingsFolder = s.ClipsFolder;
        s.Record.CaptureTarget = "FullScreen";
        s.Clip.SaveDurationSeconds = (int)clipSeconds;
        s.Clip.ExtraHistorySeconds = 2;
        s.Clip.SegmentSeconds = 1;
        s.Clip.SizeLimitEnabled = true;
        s.Clip.SizeLimitMB = 25;
        s.Performance.MinFreeDiskGB = 0.05;
        s.Performance.FfmpegThreads = 2;
        s.Record.SizeLimitEnabled = false;
        s.Record.Fps = 30;
        return s;
    }
}
