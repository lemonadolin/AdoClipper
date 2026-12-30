using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AdoClipper.Core;

public sealed record MediaRange(int SourceIndex, double Start, double End);
public sealed record CropRect(int Width, int Height, int X, int Y);
public sealed record Caption(string Text, double Start, double End, double X, double Y, int FontSize = 42);
public sealed record BlurBox(int X, int Y, int Width, int Height, double Start, double End);
public sealed record ZoomMoment(double Start, double End, double Factor = 1.4, double FocusX = 0.5, double FocusY = 0.5);

public sealed class EditorState
{
    public List<string> Sources { get; set; } = new();
    public List<MediaRange> Ranges { get; set; } = new();
    public CropRect? Crop { get; set; }
    public double Speed { get; set; } = 1.0;
    public double Volume { get; set; } = 1.0; // 0..2
    public double FadeInSeconds { get; set; }
    public double FadeOutSeconds { get; set; }
    public List<Caption> Captions { get; set; } = new();
    public List<BlurBox> BlurBoxes { get; set; } = new();
    public List<ZoomMoment> Zooms { get; set; } = new();

    public EditorState Clone() => JsonSerializer.Deserialize<EditorState>(JsonSerializer.Serialize(this))!;

    public double SourceDuration(IReadOnlyList<MediaInfo> infos, int rangeIndex)
    {
        var r = Ranges[rangeIndex];
        return Math.Max(0, r.End - r.Start);
    }

    public double OutputDuration(IReadOnlyList<double> sourceDurations)
    {
        double sum = 0;
        foreach (var r in Ranges)
        {
            if (r.SourceIndex < 0 || r.SourceIndex >= sourceDurations.Count) continue;
            double end = r.End <= 0 ? sourceDurations[r.SourceIndex] : Math.Min(r.End, sourceDurations[r.SourceIndex]);
            sum += Math.Max(0, end - r.Start);
        }
        return Speed > 0 ? sum / Speed : sum;
    }
}

public enum EditorExportMode { Fast, Precise }

public sealed class EditorExportOptions
{
    public EditorExportMode Mode { get; set; } = EditorExportMode.Precise;
    public string OutputPath { get; set; } = "";
    public long LimitBytes { get; set; } // 0 = off
    public QualityPriority Priority { get; set; } = QualityPriority.Balanced;
    public int Threads { get; set; } = 2;
    public EncoderKind Encoder { get; set; } = EncoderKind.Libx264;
    public string? FontFile { get; set; }
}

public sealed record EditorExportResult(bool Success, string? Path, string Message, bool ReEncoded, bool KeyframeSnapped);

/// <summary>Builds and runs editor exports. The original file is never modified: output always goes to a new file.</summary>
public sealed class EditorService
{
    private static readonly double[] Factors = { 1.0, 0.82, 0.65, 0.5 };

    public static bool NeedsReEncode(EditorState s)
        => s.Crop != null || Math.Abs(s.Speed - 1) > 0.001 || Math.Abs(s.Volume - 1) > 0.001 || s.FadeInSeconds > 0 || s.FadeOutSeconds > 0
           || s.Captions.Count > 0 || s.BlurBoxes.Count > 0 || s.Zooms.Count > 0 || s.Ranges.Count > 1;

    /// <summary>Split the kept ranges into (source, start, end) with real source bounds.</summary>
    public static List<MediaRange> NormalizeRanges(EditorState s, IReadOnlyList<MediaInfo> infos)
    {
        var list = new List<MediaRange>();
        if (s.Ranges.Count == 0)
            for (int i = 0; i < s.Sources.Count; i++) list.Add(new MediaRange(i, 0, infos[i].DurationSeconds));
        else
        {
            foreach (var r in s.Ranges)
            {
                if (r.SourceIndex < 0 || r.SourceIndex >= s.Sources.Count) continue;
                double dur = infos[r.SourceIndex].DurationSeconds;
                double start = Math.Clamp(r.Start, 0, dur);
                double end = r.End <= 0 ? dur : Math.Clamp(r.End, 0, dur);
                if (end - start > 0.01) list.Add(new MediaRange(r.SourceIndex, start, end));
            }
        }
        return list;
    }

    public static List<string> BuildArgs(EditorState s, IReadOnlyList<MediaInfo> infos, EditorExportOptions o, string workDir)
    {
        var ranges = NormalizeRanges(s, infos);
        bool allHaveAudio = ranges.Count > 0 && ranges.All(r => infos[r.SourceIndex].HasAudio);
        var usedSources = ranges.Select(r => r.SourceIndex).Distinct().ToList();
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" };

        bool fast = o.Mode == EditorExportMode.Fast && !NeedsReEncode(s);
        if (fast)
        {
            if (ranges.Count == 1)
            {
                var r = ranges[0];
                args.AddRange(new[] { "-ss", F(r.Start), "-i", s.Sources[r.SourceIndex], "-t", F(Math.Max(0.05, r.End - r.Start)) });
                args.AddRange(new[] { "-map", "0:v:0?", "-map", "0:a:0?", "-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", o.OutputPath });
                return args;
            }
            // Several ranges without re-encode: concat demuxer with inpoint/outpoint.
            var listPath = Path.Combine(workDir, "edit_list.txt");
            var sb = new StringBuilder("ffconcat version 1.0\n");
            foreach (var r in ranges)
            {
                var p = s.Sources[r.SourceIndex].Replace("\\", "/").Replace("'", "'\\''");
                sb.Append("file '").Append(p).Append("'\n");
                sb.Append("inpoint ").Append(F(r.Start)).Append('\n');
                sb.Append("outpoint ").Append(F(r.End)).Append('\n');
            }
            File.WriteAllText(listPath, sb.ToString(), new UTF8Encoding(false));
            args.AddRange(new[] { "-f", "concat", "-safe", "0", "-i", listPath, "-map", "0:v:0?", "-map", "0:a:0?", "-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", o.OutputPath });
            return args;
        }

        // Precise: re-encode with filter_complex.
        foreach (var src in usedSources) args.AddRange(new[] { "-i", s.Sources[src] });
        var fc = new StringBuilder();
        int k = ranges.Count;
        for (int i = 0; i < k; i++)
        {
            var r = ranges[i];
            int inIdx = usedSources.IndexOf(r.SourceIndex);
            fc.Append($"[{inIdx}:v]trim=start={F(r.Start)}:end={F(r.End)},setpts=PTS-STARTPTS[v{i}];");
            if (allHaveAudio) fc.Append($"[{inIdx}:a]atrim=start={F(r.Start)}:end={F(r.End)},asetpts=PTS-STARTPTS[a{i}];");
        }
        if (k == 1) { fc.Append("[v0]null[vcat];"); if (allHaveAudio) fc.Append("[a0]anull[acat];"); }
        else
        {
            var inputs = new StringBuilder();
            for (int i = 0; i < k; i++) { inputs.Append($"[v{i}]"); if (allHaveAudio) inputs.Append($"[a{i}]"); }
            fc.Append($"{inputs}concat=n={k}:v=1:a={(allHaveAudio ? 1 : 0)}[vcat]{(allHaveAudio ? "[acat]" : "")};");
        }

        // Video chain.
        var vchain = new List<string>();
        double speed = Math.Clamp(s.Speed, 0.25, 4.0);
        if (Math.Abs(speed - 1) > 0.001) vchain.Add($"setpts=PTS/{F(speed)}");
        if (s.Crop != null)
        {
            var c = s.Crop!;
            vchain.Add($"crop={c.Width}:{c.Height}:{c.X}:{c.Y}");
        }
        if (s.Zooms.Count > 0)
        {
            var z = s.Zooms[0];
            int w = s.Crop?.Width ?? infos[usedSources[0]].Width;
            int h = s.Crop?.Height ?? infos[usedSources[0]].Height;
            int zfps = (int)Math.Round(infos[usedSources[0]].Fps > 0 ? infos[usedSources[0]].Fps : 30);
            if (w <= 0) w = 1280; if (h <= 0) h = 720;
            double factor = Math.Clamp(z.Factor, 1.0, 3.0);
            // zoompan evaluates z per output frame; "in" is the input frame number, so in/fps is the clip time.
            // Commas inside the z expression must be escaped for the filtergraph parser.
            vchain.Add($"zoompan=z='1+({F(factor)}-1)*between(in/{zfps}\\,{F(z.Start)}\\,{F(z.End)})':x='(iw-iw/zoom)*{F(z.FocusX)}':y='(ih-ih/zoom)*{F(z.FocusY)}':d=1:s={w}x{h}:fps={zfps}");
        }
        foreach (var cap in s.Captions)
        {
            var tf = Path.Combine(workDir, $"cap_{Guid.NewGuid():N}.txt");
            File.WriteAllText(tf, cap.Text ?? "", new UTF8Encoding(false));
            var font = !string.IsNullOrWhiteSpace(o.FontFile) && File.Exists(o.FontFile) ? $"fontfile='{o.FontFile!.Replace("\\", "/").Replace(":", "\\:")}':" : "";
            var tfEsc = tf.Replace("\\", "/").Replace(":", "\\:");
            vchain.Add($"drawtext={font}textfile='{tfEsc}':enable='between(t,{F(cap.Start)},{F(cap.End)})':x=(w-text_w)*{F(cap.X)}:y=(h-text_h)*{F(cap.Y)}:fontsize={cap.FontSize}:fontcolor=white:borderw=3:bordercolor=black@0.8");
        }
        string vOut = "vcat";
        if (vchain.Count > 0)
        {
            fc.Append("[vcat]").Append(string.Join(",", vchain)).Append("[vmid];");
            vOut = "vmid";
        }
        // Blur boxes (each one splits the stream so the blur is laid over the original).
        int bIdx = 0;
        foreach (var b in s.BlurBoxes)
        {
            string next = $"vb{bIdx}";
            fc.Append($"[{vOut}]split=2[b{bIdx}base][b{bIdx}src];[b{bIdx}src]crop={b.Width}:{b.Height}:{b.X}:{b.Y},boxblur=14:2[b{bIdx}blur];[b{bIdx}base][b{bIdx}blur]overlay={b.X}:{b.Y}:enable='between(t,{F(b.Start)},{F(b.End)})'[{next}];");
            vOut = next; bIdx++;
        }
        // Fades.
        if (s.FadeInSeconds > 0) { fc.Append($"[{vOut}]fade=t=in:st=0:d={F(s.FadeInSeconds)}[vfadein];"); vOut = "vfadein"; }
        if (s.FadeOutSeconds > 0)
        {
            double total = s.OutputDuration(infos.Select(i => i.DurationSeconds).ToList());
            fc.Append($"[{vOut}]fade=t=out:st={F(Math.Max(0, total - s.FadeOutSeconds))}:d={F(s.FadeOutSeconds)}[vfadeout];");
            vOut = "vfadeout";
        }
        fc.Append($"[{vOut}]null[vout];");

        // Audio chain.
        if (allHaveAudio)
        {
            var achain = new List<string>();
            var vol = Math.Clamp(s.Volume, 0, 2);
            if (Math.Abs(vol - 1) > 0.001) achain.Add($"volume={F(vol)}");
            if (Math.Abs(speed - 1) > 0.001)
            {
                double sp = speed;
                while (sp > 2.0) { achain.Add("atempo=2.0"); sp /= 2.0; }
                while (sp < 0.5) { achain.Add("atempo=0.5"); sp /= 0.5; }
                achain.Add($"atempo={F(sp)}");
            }
            if (s.FadeInSeconds > 0) achain.Add($"afade=t=in:st=0:d={F(s.FadeInSeconds)}");
            if (s.FadeOutSeconds > 0)
            {
                double total = s.OutputDuration(infos.Select(i => i.DurationSeconds).ToList());
                achain.Add($"afade=t=out:st={F(Math.Max(0, total - s.FadeOutSeconds))}:d={F(s.FadeOutSeconds)}");
            }
            fc.Append("[acat]").Append(achain.Count > 0 ? string.Join(",", achain) : "anull").Append("[aout];");
        }

        args.AddRange(new[] { "-filter_complex", fc.ToString(), "-map", "[vout]" });
        if (allHaveAudio) args.AddRange(new[] { "-map", "[aout]" });
        double outDur = SimpleOutputDuration(s, infos, ranges);
        int fps = 30;
        int vkbps = 6000;
        if (o.LimitBytes > 0)
        {
            var plan = SizeMath.Plan(o.LimitBytes, Math.Max(1, outDur), o.Priority, infos[usedSources[0]].Width, infos[usedSources[0]].Height, (int)Math.Round(infos[usedSources[0]].Fps > 0 ? infos[usedSources[0]].Fps : 30));
            vkbps = plan.VideoKbps;
            fps = plan.Fps;
        }
        args.AddRange(new[] { "-r", fps.ToString(), "-fps_mode", "cfr" });
        args.AddRange(new[] { "-maxrate", $"{vkbps}k" });
        var enc = new List<string>();
        CaptureArgs.AddEncoder(enc, o.Encoder, vkbps, o.Threads);
        // Remove the first "-c:v X" pair duplicates are fine; AddEncoder adds codec + rate controls.
        args.AddRange(enc);
        if (allHaveAudio) args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2" });
        args.AddRange(new[] { "-t", F(outDur), "-movflags", "+faststart", o.OutputPath });
        return args;
    }

    private static double SimpleOutputDuration(EditorState s, IReadOnlyList<MediaInfo> infos, List<MediaRange> ranges)
    {
        double sum = ranges.Sum(r => r.End - r.Start);
        return s.Speed > 0 ? sum / s.Speed : sum;
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Run the export. Never touches the source files; writes to a new file and checks the size limit.</summary>
    public async Task<EditorExportResult> ExportAsync(EditorState s, IReadOnlyList<MediaInfo> infos, EditorExportOptions o, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (s.Sources.Count == 0) return new EditorExportResult(false, null, "Nothing to export yet.", false, false);
        if (o.LimitBytes > 0 && o.Mode == EditorExportMode.Fast && NeedsReEncode(s))
            o.Mode = EditorExportMode.Precise; // filters always need a re-encode
        var work = WorkDirs.Create("adoedit_");
        Directory.CreateDirectory(work);
        try
        {
            var outDir = Path.GetDirectoryName(o.OutputPath)!;
            Directory.CreateDirectory(outDir);
            var tmpOut = Path.Combine(work, "out" + Path.GetExtension(o.OutputPath));
            var opts = new EditorExportOptions
            {
                Mode = o.Mode, OutputPath = tmpOut, LimitBytes = o.LimitBytes, Priority = o.Priority, Threads = o.Threads, Encoder = o.Encoder, FontFile = o.FontFile
            };
            bool keySnapped = o.Mode == EditorExportMode.Fast;
            if (o.LimitBytes <= 0 || o.Mode == EditorExportMode.Fast)
            {
                progress?.Report("Exporting…");
                var args = BuildArgs(s, infos, opts, work);
                var r = await Ffmpeg.RunEnsuringDirAsync(args, 900_000, ct);
                if (!r.Ok || Ffmpeg.FileSize(tmpOut) == 0) return new EditorExportResult(false, null, "The export failed: " + r.LastErrorLines, o.Mode != EditorExportMode.Fast, keySnapped);
                if (o.LimitBytes > 0 && Ffmpeg.FileSize(tmpOut) > o.LimitBytes)
                {
                    // Fast copy came out over the limit: redo precisely with the bitrate budget.
                    o.Mode = EditorExportMode.Precise;
                    return await ExportAsync(s, infos, o, progress, ct);
                }
            }
            else
            {
                double dur = s.OutputDuration(infos.Select(i => i.DurationSeconds).ToList());
                bool ok = false;
                foreach (var factor in Factors)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report("Exporting with size limit…");
                    var args = BuildArgs(s, infos, opts, work);
                    // Rebuild with the scaled video bitrate: replace the "-b:v Xk" and rate controls.
                    args = ScaleVideoBitrate(args, factor);
                    var r = await Ffmpeg.RunEnsuringDirAsync(args, 900_000, ct);
                    long sz = Ffmpeg.FileSize(tmpOut);
                    if (r.Ok && sz > 0 && sz <= o.LimitBytes) { ok = true; break; }
                }
                if (!ok) return new EditorExportResult(false, null, "The export could not fit under the size limit. Shorten the clip or raise the limit.", true, false);
            }
            var final = o.OutputPath;
            if (File.Exists(final)) final = Naming.UniquePath(outDir, Path.GetFileName(final));
            File.Move(tmpOut, final);
            var meta = ClipMeta.Read(s.Sources[0]);
            ClipMeta.Write(final, new ClipMetadata
            {
                Game = meta?.Game ?? "", Kind = "clip", DurationSeconds = s.OutputDuration(infos.Select(i => i.DurationSeconds).ToList()),
                SavedUtc = DateTime.UtcNow, Rating = "Edited", SizeLimitMB = SizeMath.BytesToMb(o.LimitBytes), LimitApplied = o.LimitBytes > 0,
            });
            Log.Info($"Editor export: {final} ({new FileInfo(final).Length} bytes)");
            return new EditorExportResult(true, final, keySnapped ? "Exported in Fast mode. Cuts snap to the nearest keyframe; use Precise for exact frames." : "Exported.", o.Mode != EditorExportMode.Fast, keySnapped);
        }
        catch (OperationCanceledException)
        {
            return new EditorExportResult(false, null, "Export cancelled.", false, false);
        }
        catch (Exception ex)
        {
            Log.Error("Editor export failed", ex);
            return new EditorExportResult(false, null, "The export failed: " + ex.Message, false, false);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }
    }

    private static List<string> ScaleVideoBitrate(List<string> args, double factor)
    {
        var res = new List<string>(args.Count);
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if ((a == "-b:v" || a == "-maxrate" || a == "-bufsize") && i + 1 < args.Count)
            {
                res.Add(a);
                var v = args[++i];
                var num = new string(v.TakeWhile(c => char.IsDigit(c)).ToArray());
                if (int.TryParse(num, out var kbps))
                {
                    int scaled = Math.Max(32, (int)(kbps * factor));
                    res.Add(v.Replace(num, scaled.ToString()));
                }
                else res.Add(v);
            }
            else res.Add(a);
        }
        return res;
    }

    /// <summary>Export a GIF. Returns the new file path.</summary>
    public async Task<EditorExportResult> ExportGifAsync(EditorState s, IReadOnlyList<MediaInfo> infos, IReadOnlyList<MediaRange> ranges, string outputPath, int width, int fps, CancellationToken ct = default)
    {
        if (ranges.Count == 0) return new EditorExportResult(false, null, "Nothing to export.", false, false);
        var r = ranges[0];
        double start = r.Start, end = r.End;
        var args = new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", F(start), "-to", F(end), "-i", s.Sources[r.SourceIndex],
            "-vf", $"fps={fps},scale={width}:-1:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer", "-loop", "0", outputPath
        };
        var res = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 600_000, true, ct);
        if (!res.Ok || !File.Exists(outputPath)) return new EditorExportResult(false, null, "The GIF could not be made: " + res.LastErrorLines, true, false);
        return new EditorExportResult(true, outputPath, "GIF saved.", true, false);
    }

    public async Task<EditorExportResult> ExportStillAsync(EditorState s, IReadOnlyList<MediaInfo> infos, string sourcePath, double time, string outputPath, CancellationToken ct = default)
    {
        var args = new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", F(Math.Max(0, time)), "-i", sourcePath, "-frames:v", "1", outputPath };
        var res = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 60_000, true, ct);
        if (!res.Ok || !File.Exists(outputPath)) return new EditorExportResult(false, null, "The frame could not be saved: " + res.LastErrorLines, false, false);
        return new EditorExportResult(true, outputPath, "Still frame saved.", false, false);
    }

    /// <summary>Generate a strip of small frames for the timeline (proxy images).</summary>
    public async Task<List<string>> ExtractTimelineAsync(string source, double start, double duration, int count, int width, string cacheDir, CancellationToken ct = default)
    {
        Directory.CreateDirectory(cacheDir);
        var list = new List<string>();
        if (duration <= 0.05) return list;
        double step = duration / Math.Max(1, count);
        var tasks = new List<Task>();
        for (int i = 0; i < count; i++)
        {
            double t = start + i * step + step * 0.25;
            var outPath = Path.Combine(cacheDir, $"tl_{Math.Abs(source.GetHashCode())}_{count}_{i}_{t:0.0}.jpg");
            list.Add(outPath);
            if (File.Exists(outPath)) continue;
            tasks.Add(Task.Run(async () =>
            {
                var args = new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", F(t), "-i", source, "-frames:v", "1", "-vf", $"scale={width}:-2", "-q:v", "7", "-threads", "2", outPath };
                await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 20_000, true, ct);
            }, ct));
            if (tasks.Count >= 2) { await Task.WhenAny(tasks); tasks.RemoveAll(t => t.IsCompleted); }
        }
        try { await Task.WhenAll(tasks); } catch { }
        return list.Where(File.Exists).ToList();
    }

    public async Task<string?> ExtractWaveformAsync(string source, string cacheDir, int width = 900, int height = 90, CancellationToken ct = default)
    {
        Directory.CreateDirectory(cacheDir);
        var outPath = Path.Combine(cacheDir, $"wave_{Math.Abs(source.GetHashCode())}_{width}.png");
        if (File.Exists(outPath)) return outPath;
        var args = new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", source, "-filter_complex",
            $"aformat=channel_layouts=mono,showwavespic=s={width}x{height}:colors=#FF7EB6", "-frames:v", "1", outPath
        };
        var res = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 60_000, true, ct);
        return res.Ok && File.Exists(outPath) ? outPath : null;
    }
}
