using System.Diagnostics;
using System.Globalization;

namespace AdoClipper.Core;

public enum EncoderKind { Qsv, Nvenc, Amf, Libx264 }

public sealed record EncoderCheck(string Name, bool Works, string Detail);

public sealed record EncoderDetection(EncoderKind Chosen, bool IsHardware, string Name, IReadOnlyList<EncoderCheck> Checks, string Warning)
{
    public string DisplayName => Name;
}

public static class EncoderDetector
{
    public static string CodecName(EncoderKind k) => k switch
    {
        EncoderKind.Qsv => "h264_qsv",
        EncoderKind.Nvenc => "h264_nvenc",
        EncoderKind.Amf => "h264_amf",
        _ => "libx264",
    };

    public static string FriendlyName(EncoderKind k) => k switch
    {
        EncoderKind.Qsv => "Intel Quick Sync (H.264)",
        EncoderKind.Nvenc => "NVIDIA NVENC (H.264)",
        EncoderKind.Amf => "AMD AMF (H.264)",
        _ => "Software H.264 (libx264)",
    };

    private static readonly (EncoderKind Kind, string Proc, string Params)[] Candidates =
    {
        (EncoderKind.Qsv, "h264_qsv", ""),
        (EncoderKind.Nvenc, "h264_nvenc", ""),
        (EncoderKind.Amf, "h264_amf", ""),
        (EncoderKind.Libx264, "libx264", ""),
    };

    /// <summary>Run a tiny real test encode for each encoder instead of trusting a hardware list.</summary>
    public static async Task<EncoderDetection> DetectAsync(string preferred = "auto", CancellationToken ct = default)
    {
        var checks = new List<EncoderCheck>();
        var order = Candidates.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(preferred) && !string.Equals(preferred, "auto", StringComparison.OrdinalIgnoreCase))
        {
            // Keep the preferred encoder first, then the rest in normal order.
            order = Candidates.OrderBy(c => string.Equals(CodecName(c.Kind), preferred, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Kind.ToString(), preferred, StringComparison.OrdinalIgnoreCase) ? 0 : 1);
        }
        EncoderKind? chosen = null;
        foreach (var c in order)
        {
            var args = new[]
            {
                "-hide_banner", "-loglevel", "error", "-nostdin", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30",
                "-t", "0.3", "-c:v", c.Proc, "-pix_fmt", "yuv420p", "-f", "null", "-"
            };
            var r = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 20_000, true, ct);
            bool ok = r.Ok;
            string detail = ok ? "Test encode passed." : (r.TimedOut ? "Test encode timed out." : Trunc(r.LastErrorLines));
            checks.Add(new EncoderCheck(FriendlyName(c.Kind), ok, detail));
            if (ok && chosen == null) chosen = c.Kind;
            if (chosen != null && string.Equals(preferred, "auto", StringComparison.OrdinalIgnoreCase)) break;
        }
        var final = chosen ?? EncoderKind.Libx264;
        if (chosen == null) checks.Add(new EncoderCheck("Software H.264 (libx264)", false, "No encoder worked."));
        string warning = final == EncoderKind.Libx264
            ? "No hardware encoder worked. Software encoding is used and will cost CPU. Check your graphics driver (Intel Arc needs the latest driver for Quick Sync)."
            : "";
        Log.Info($"Encoder detection: chose {FriendlyName(final)}. " + string.Join("; ", checks.Select(c => $"{c.Name}={(c.Works ? "ok" : "no")}")));
        return new EncoderDetection(final, final != EncoderKind.Libx264, FriendlyName(final), checks, warning);
    }

    private static string Trunc(string s) => s.Length <= 120 ? s : s[..120];
}

public enum CaptureKind { Desktop, Region, Window, Fake }

public sealed class CaptureSpec
{
    public CaptureKind Kind { get; set; } = CaptureKind.Fake;
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
    public int SegmentSeconds { get; set; } = 2;
    public string OutputPattern { get; set; } = "";
    public EncoderKind Encoder { get; set; } = EncoderKind.Libx264;
    public int VideoKbps { get; set; } = 4000;
    public int AudioKbps { get; set; } = 128;
    public int Threads { get; set; } = 2;
    public bool WithAudio { get; set; } = true;
    public bool AudioTone { get; set; } = true;
    public string? FontFile { get; set; }
    public string WindowTitle { get; set; } = "";
    public string Region { get; set; } = "";
    public string MicrophoneDevice { get; set; } = "";
    public string LoopbackDevice { get; set; } = "";
    public bool HighMotion { get; set; } = false;
    public bool ShowCursor { get; set; } = true;
    public bool NoEncode { get; set; } = false; // used by tests that only need synthetic raw output
}

/// <summary>Builds ffmpeg arguments for capture. Kept separate so tests can inspect the exact command line.</summary>
public static class CaptureArgs
{
    public static List<string> Build(CaptureSpec s)
    {
        var a = new List<string> { "-hide_banner", "-loglevel", "error", "-nostats", "-y" };
        switch (s.Kind)
        {
            case CaptureKind.Fake:
                a.AddRange(new[] { "-re", "-f", "lavfi", "-i", $"testsrc2=size={Even(s.Width)}x{Even(s.Height)}:rate={s.Fps}" });
                if (s.WithAudio)
                    a.AddRange(new[] { "-re", "-f", "lavfi", "-i", $"sine=frequency=440:sample_rate=48000:beep_factor=4" });
                break;
            case CaptureKind.Desktop:
            case CaptureKind.Region:
                a.AddRange(new[] { "-f", "gdigrab", "-framerate", s.Fps.ToString(), "-draw_mouse", s.ShowCursor ? "1" : "0", "-thread_queue_size", "512" });
                if (s.Kind == CaptureKind.Region && TryParseRegion(s.Region, out var rx, out var ry, out var rw, out var rh))
                {
                    a.AddRange(new[] { "-offset_x", rx.ToString(), "-offset_y", ry.ToString(), "-video_size", $"{Even(rw)}x{Even(rh)}", "-i", "desktop" });
                }
                else a.AddRange(new[] { "-i", "desktop" });
                break;
            case CaptureKind.Window:
                a.AddRange(new[] { "-f", "gdigrab", "-framerate", s.Fps.ToString(), "-draw_mouse", s.ShowCursor ? "1" : "0", "-thread_queue_size", "512", "-i", "title=" + s.WindowTitle });
                break;
        }
        if (s.Kind != CaptureKind.Fake)
        {
            if (s.WithAudio && !string.IsNullOrWhiteSpace(s.LoopbackDevice))
                a.AddRange(new[] { "-f", "dshow", "-thread_queue_size", "512", "-i", $"audio={s.LoopbackDevice}" });
            if (s.WithAudio && !string.IsNullOrWhiteSpace(s.MicrophoneDevice))
                a.AddRange(new[] { "-f", "dshow", "-thread_queue_size", "512", "-i", $"audio={s.MicrophoneDevice}" });
        }

        // Video filters: visible running timestamp for fake footage; optional high-motion noise for stress tests.
        var vf = new List<string>();
        if (s.Kind == CaptureKind.Fake)
        {
            if (!string.IsNullOrWhiteSpace(s.FontFile) && File.Exists(s.FontFile))
            {
                var f = s.FontFile!.Replace("\\", "/").Replace(":", "\\:");
                vf.Add($"drawtext=fontfile='{f}':text='%{{pts\\:hms}}':x=24:y=24:fontsize={Math.Max(18, s.Height / 24)}:fontcolor=white:box=1:boxcolor=black@0.55:boxborderw=8");
            }
            if (s.HighMotion) vf.Add("noise=alls=55:allf=t+u");
        }
        if (vf.Count > 0) a.AddRange(new[] { "-vf", string.Join(",", vf) });

        int audioInputs = 0;
        if (s.Kind == CaptureKind.Fake && s.WithAudio) audioInputs = 1;
        if (s.Kind != CaptureKind.Fake)
        {
            if (!string.IsNullOrWhiteSpace(s.LoopbackDevice)) audioInputs++;
            if (!string.IsNullOrWhiteSpace(s.MicrophoneDevice)) audioInputs++;
        }
        a.AddRange(new[] { "-map", "0:v:0" });
        if (audioInputs > 0)
        {
            if (audioInputs == 1) a.AddRange(new[] { "-map", "1:a:0" });
            else a.AddRange(new[] { "-filter_complex", "[1:a][2:a]amix=inputs=2:duration=longest[aout]", "-map", "[aout]" });
        }

        if (s.NoEncode) a.AddRange(new[] { "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-threads", s.Threads.ToString() });
        else AddEncoder(a, s.Encoder, s.VideoKbps, s.Threads);
        if (audioInputs > 0) a.AddRange(new[] { "-c:a", "aac", "-b:a", $"{s.AudioKbps}k", "-ar", "48000", "-ac", "2" });

        a.AddRange(new[]
        {
            "-f", "segment",
            "-segment_time", s.SegmentSeconds.ToString(),
            "-reset_timestamps", "1",
            "-force_key_frames", $"expr:gte(t,n_forced*{s.SegmentSeconds})",
            "-segment_format", "matroska",
            "-flush_packets", "1",
            s.OutputPattern,
        });
        return a;
    }

    public static void AddEncoder(List<string> a, EncoderKind k, int kbps, int threads)
    {
        bool qualityMode = kbps <= 0; // recordings without a size limit keep full quality
        switch (k)
        {
            case EncoderKind.Qsv:
                a.AddRange(new[] { "-c:v", "h264_qsv", "-preset", "veryfast" });
                if (qualityMode) a.AddRange(new[] { "-global_quality", "20" });
                else a.AddRange(new[] { "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{kbps * 2}k" });
                a.AddRange(new[] { "-look_ahead", "0", "-g", "60" });
                break;
            case EncoderKind.Nvenc:
                a.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p4", "-tune", "ll" });
                if (qualityMode) a.AddRange(new[] { "-cq", "21" });
                else a.AddRange(new[] { "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{kbps * 2}k" });
                break;
            case EncoderKind.Amf:
                a.AddRange(new[] { "-c:v", "h264_amf", "-quality", "speed" });
                if (qualityMode) a.AddRange(new[] { "-qp_i", "20", "-qp_p", "22" });
                else a.AddRange(new[] { "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{kbps * 2}k" });
                break;
            default:
                a.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast" });
                if (qualityMode) a.AddRange(new[] { "-crf", "20" });
                else a.AddRange(new[] { "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{kbps * 2}k" });
                a.AddRange(new[] { "-threads", threads.ToString() });
                break;
        }
        a.AddRange(new[] { "-pix_fmt", "yuv420p" });
    }

    public static bool TryParseRegion(string? region, out int x, out int y, out int w, out int h)
    {
        x = y = 0; w = 1280; h = 720;
        var p = (region ?? "").Split(',', StringSplitOptions.TrimEntries);
        if (p.Length == 4 && int.TryParse(p[0], out x) && int.TryParse(p[1], out y) && int.TryParse(p[2], out w) && int.TryParse(p[3], out h) && w > 16 && h > 16) return true;
        return false;
    }

    public static int Even(int v) => v % 2 == 0 ? v : v + 1;
}

/// <summary>One running capture process. Writes numbered segments; reports unexpected exit so the app can restart it.</summary>
public sealed class FfmpegCaptureSession : IDisposable
{
    private Process? _process;
    private readonly Queue<string> _errors = new();
    private readonly object _errGate = new();
    public string OutputPattern { get; }
    public string Folder { get; }
    public CaptureSpec Spec { get; }
    public DateTime StartedUtc { get; private set; }
    public bool Running => _process != null && !_process.HasExited;
    public event Action<int>? Exited;

    /// <summary>The last error lines FFmpeg printed before it stopped (empty if it printed nothing).</summary>
    public string LastError
    {
        get { lock (_errGate) return string.Join(" | ", _errors.TakeLast(4)); }
    }

    public FfmpegCaptureSession(CaptureSpec spec)
    {
        Spec = spec;
        OutputPattern = spec.OutputPattern;
        Folder = Path.GetDirectoryName(spec.OutputPattern) ?? ".";
    }

    public bool Start(out string error)
    {
        error = "";
        var ff = FfmpegLocator.Ffmpeg;
        if (!File.Exists(ff)) { error = "FFmpeg was not found. Put ffmpeg.exe in the tools folder next to AdoClipper.exe."; return false; }
        Directory.CreateDirectory(Folder);
        var args = CaptureArgs.Build(Spec);
        var psi = ProcessRunner.Info(ff, args, redirect: false);
        psi.RedirectStandardInput = true;
        psi.RedirectStandardError = true;
        try
        {
            _process = Process.Start(psi);
            if (_process == null) { error = "Could not start FFmpeg."; return false; }
            ProcessRunner.LowerPriority(_process);
            StartedUtc = DateTime.UtcNow;
            lock (_errGate) _errors.Clear();
            var p = _process;
            // Keep FFmpeg's error output: when the capture stops, these lines say why.
            p.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                var line = e.Data.Trim();
                lock (_errGate) { _errors.Enqueue(line); while (_errors.Count > 12) _errors.Dequeue(); }
                Log.Warn($"ffmpeg capture: {line}");
            };
            p.BeginErrorReadLine();
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) => { try { Exited?.Invoke(p.ExitCode); } catch (Exception ex) { Log.Warn($"Capture exit handler failed: {ex.Message}"); } };
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not start FFmpeg: {ex.Message}";
            Log.Error("Capture start failed", ex);
            return false;
        }
    }

    /// <summary>Ask FFmpeg to finish cleanly ("q"), then kill if it does not stop in time.</summary>
    public async Task StopAsync(int waitMs = 5000)
    {
        var p = _process;
        if (p == null) return;
        try
        {
            if (!p.HasExited)
            {
                try { await p.StandardInput.WriteAsync("q\n"); await p.StandardInput.FlushAsync(); } catch { /* process may already be closing */ }
                using var cts = new CancellationTokenSource(waitMs);
                try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { }
                if (!p.HasExited) { try { p.Kill(entireProcessTree: true); } catch { } }
            }
        }
        catch (Exception ex) { Log.Warn($"Capture stop: {ex.Message}"); }
        finally
        {
            try { _process?.Dispose(); } catch { }
            _process = null;
        }
    }

    public void Dispose()
    {
        var p = _process;
        _process = null;
        if (p != null)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            try { p.Dispose(); } catch { }
        }
    }
}
