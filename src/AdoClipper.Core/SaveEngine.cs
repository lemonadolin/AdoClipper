using System.Globalization;
using System.Text;

namespace AdoClipper.Core;

public sealed record SaveRequest(
    double DurationSeconds,
    long LimitBytes, // 0 = no limit
    QualityPriority Priority,
    string SaveFolder,
    string Game,
    string FileNameTemplate,
    SubfolderMode Subfolders,
    bool KeepFullQualityCopy,
    int Threads = 2,
    EncoderKind Encoder = EncoderKind.Libx264,
    int AudioKbps = SizeMath.DefaultAudioKbps);

/// <summary>What the save is about to do. Raised fast so Rewind Peek can show the start right away.</summary>
public sealed record SavePlanEvent(SaveRequest Request, IReadOnlyList<SegmentInfo> Segments, double TrimFromStartSeconds, double DurationSeconds, int AnchorIndex, string? ReplacePath);

public sealed record SaveOutcome(
    bool Success,
    string? FilePath,
    string? FullQualityPath,
    string? Error,
    string Message,
    double SavedDurationSeconds,
    long SizeBytes,
    bool ReEncoded,
    bool ShortenedFromStart,
    bool ReplacedExisting,
    long LimitBytes);

/// <summary>Saves clips from the rolling buffer. Never writes a file over the size limit.</summary>
public sealed class ClipSaveService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _waiting;
    public int QueueLength => _waiting + (_gate.CurrentCount == 0 ? 1 : 0);

    public event Action<SavePlanEvent>? SavePlanned;
    public event Action<string>? Stage;

    private static readonly double[] BitrateFactors = { 1.0, 0.82, 0.66 };

    public async Task<SaveOutcome> SaveAsync(SegmentBuffer buffer, SaveRequest req, int? anchorIndex = null,
        string? replacePath = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _waiting);
        try
        {
            await _gate.WaitAsync(ct);
            try
            {
                Interlocked.Decrement(ref _waiting);
                return await SaveCoreAsync(buffer, req, anchorIndex, replacePath, progress, ct);
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException)
        {
            return new SaveOutcome(false, null, null, "Cancelled", "The save was cancelled.", 0, 0, false, false, false, req.LimitBytes);
        }
        finally
        {
            // If we were cancelled before reaching the decrement point, keep the counter honest.
        }
    }

    private async Task<SaveOutcome> SaveCoreAsync(SegmentBuffer buffer, SaveRequest req, int? anchorIndex, string? replacePath,
        IProgress<string>? progress, CancellationToken ct)
    {
        void Report(string msg) { progress?.Report(msg); Stage?.Invoke(msg); }
        var work = WorkDirs.Create("adoclip_");
        Directory.CreateDirectory(work);
        try
        {
            int anchor = anchorIndex ?? buffer.NewestIndex;
            var picked = buffer.GetEndingAt(anchor, req.DurationSeconds);
            if (picked.Count == 0)
                return new SaveOutcome(false, null, null, "NoFootage", "There is no footage yet. Give the capture a moment, then try again.", 0, 0, false, false, false, req.LimitBytes);

            double requested = req.DurationSeconds;
            double total = picked.Sum(s => s.DurationSeconds);
            double duration = Math.Min(requested, total);
            double trimFromStart = Math.Max(0, total - duration);

            // Tell the UI (and Rewind Peek) where the clip starts before any encoding starts.
            SavePlanned?.Invoke(new SavePlanEvent(req, picked, trimFromStart, duration, anchor, replacePath));
            Report("Preparing the clip…");

            var materialized = Materialize(picked, work);
            bool? tooShort = total + 0.5 < requested;

            string? lastSizeProblem = null;
            SizePlan? lastPlan = null;
            int shortenRounds = 0;
            bool reEncoded = false;
            bool shortened = false;
            long finalSize = 0;
            string finalFile = Path.Combine(work, "final.mp4");
            SizePlan? limitingPlan = null;
            string? planReason = null;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var (trimmed, inpoint) = ApplyTrim(materialized, trimFromStart);
                if (trimmed.Count == 0)
                    return new SaveOutcome(false, null, null, "NoFootage", "There is no footage left in the buffer for this clip.", 0, 0, false, false, false, req.LimitBytes);
                var listPath = WriteConcatList(work, trimmed, inpoint);
                await Ffmpeg.RunEnsuringDirAsync(ConcatArgs(listPath, Path.Combine(work, "copy.mp4")), 180_000, ct);
                long copySize = Ffmpeg.FileSize(Path.Combine(work, "copy.mp4"));
                if (copySize == 0)
                    return new SaveOutcome(false, null, null, "EncodeFailed", "The clip could not be saved (FFmpeg did not produce a file). The footage is still in the buffer.", 0, 0, false, false, false, req.LimitBytes);

                if (req.LimitBytes <= 0 || copySize <= req.LimitBytes)
                {
                    File.Move(Path.Combine(work, "copy.mp4"), finalFile, true);
                    finalSize = copySize;
                    reEncoded = false;
                    break;
                }

                // Over the limit: re-encode with a bitrate picked from the real file's resolution.
                var src = await Ffprobe.ProbeAsync(Path.Combine(work, "copy.mp4"));
                int sw = src?.Width ?? 1280, sh = src?.Height ?? 720;
                int sfps = src is { Fps: > 0 } ? (int)Math.Round(src.Fps) : 30;
                var plan = SizeMath.Plan(req.LimitBytes, duration, req.Priority, sw, sh, sfps, req.AudioKbps);
                lastPlan = plan;
                limitingPlan = plan;

                var encodeList = WriteConcatList(work, trimmed, inpoint);
                bool encodedOk = false;
                foreach (var factor in BitrateFactors)
                {
                    ct.ThrowIfCancellationRequested();
                    int kbps = Math.Max(32, (int)(plan.VideoKbps * factor));
                    Report($"Making the clip smaller ({plan.Height}p{plan.Fps}, {plan.Rating})…");
                    var outPath = Path.Combine(work, "enc.mp4");
                    var res = await Ffmpeg.RunEnsuringDirAsync(EncodeArgs(encodeList, outPath, plan.Width, plan.Height, plan.Fps, kbps, req, plan.AudioKbps), 300_000, ct);
                    long sz = Ffmpeg.FileSize(outPath);
                    if (sz == 0) { lastSizeProblem = "FFmpeg did not produce a file: " + res.LastErrorLines; continue; }
                    if (sz <= req.LimitBytes)
                    {
                        File.Move(outPath, finalFile, true);
                        finalSize = sz;
                        reEncoded = true;
                        encodedOk = true;
                        break;
                    }
                    lastSizeProblem = null;
                }
                if (encodedOk) break;

                // Still too big: shorten the clip from the start, keeping the newest moments.
                shortenRounds++;
                if (shortenRounds > 4 || duration < 6)
                    return new SaveOutcome(false, null, null, "TooBig", "This clip could not be made small enough without cutting it to almost nothing. Nothing was saved.", 0, 0, false, true, false, req.LimitBytes);
                long lastSize = Ffmpeg.FileSize(finalFile) > 0 ? Ffmpeg.FileSize(finalFile) : copySize;
                if (lastSize <= 0) lastSize = copySize;
                double keep = Math.Clamp((double)req.LimitBytes / lastSize * 0.94, 0.2, 0.95);
                double newDuration = Math.Max(4, duration * keep);
                trimFromStart += duration - newDuration;
                duration = newDuration;
                shortened = true;
                planReason = $"{req.DurationSeconds:0} s did not fit in {SizeMath.BytesToMb(req.LimitBytes):0.#} MB, so the clip was shortened from the start.";
                Report("Shortening the clip from the start to fit the size limit…");
            }

            // Resolve the destination only now that we know the real duration.
            var (folder, folderWarning) = Naming.ResolveFolder(req.SaveFolder, req.Subfolders, req.Game, DateTime.Now);
            string? savedPath;
            bool replaced = false;
            if (!string.IsNullOrEmpty(replacePath))
            {
                savedPath = replacePath!;
                File.Move(finalFile, savedPath, true);
                replaced = true;
            }
            else
            {
                var fileName = Naming.BuildFileName(req.FileNameTemplate, req.Game, DateTime.Now, duration, ".mp4");
                savedPath = Naming.UniquePath(folder, fileName);
                File.Move(finalFile, savedPath);
            }

            // Final guard: the file that lands in the folder is checked one last time.
            long landedSize = new FileInfo(savedPath).Length;
            if (req.LimitBytes > 0 && landedSize > req.LimitBytes)
            {
                try { File.Delete(savedPath); } catch (Exception ex) { Log.Warn($"Could not remove oversized clip: {ex.Message}"); }
                return new SaveOutcome(false, null, null, "TooBig", "The clip was larger than the size limit, so it was not kept. Nothing oversized was saved.", 0, 0, false, true, false, req.LimitBytes);
            }

            string? fullPath = null;
            if (req.KeepFullQualityCopy && reEncoded && req.LimitBytes > 0)
            {
                var fqName = Path.GetFileNameWithoutExtension(savedPath) + " (full quality).mp4";
                fullPath = Naming.UniquePath(folder, fqName);
                File.Copy(Path.Combine(work, "copy.mp4"), fullPath, true);
                ClipMeta.Write(fullPath, new ClipMetadata
                {
                    Game = req.Game, DurationSeconds = duration, RequestedSeconds = req.DurationSeconds, SavedUtc = DateTime.UtcNow,
                    FullQuality = true, LimitExempt = true, Rating = "Full quality", SizeLimitMB = 0,
                });
            }

            ClipMeta.Write(savedPath, new ClipMetadata
            {
                Game = req.Game, DurationSeconds = duration, RequestedSeconds = req.DurationSeconds, SavedUtc = DateTime.UtcNow,
                SizeLimitMB = SizeMath.BytesToMb(req.LimitBytes), LimitApplied = req.LimitBytes > 0, ReEncoded = reEncoded, Shortened = shortened,
                Rating = limitingPlan?.Rating ?? (req.LimitBytes > 0 ? "Full quality under limit" : "Full quality"),
                Width = limitingPlan?.Width ?? 0, Height = limitingPlan?.Height ?? 0, Fps = limitingPlan?.Fps ?? 0,
                Kind = "clip", FullQualityCopy = fullPath,
            });

            var sb = new StringBuilder();
            sb.Append(shortened
                ? $"Saved {Naming.FormatDuration(duration)} (shortened from the start to fit {SizeMath.BytesToMb(req.LimitBytes):0.#} MB)."
                : $"Saved your last {Naming.FormatDuration(duration)}.");
            if (tooShort == true) sb.Append($" Only {Naming.FormatDuration(total)} was in the buffer so far.");
            if (reEncoded && limitingPlan != null) sb.Append($" Quality: {limitingPlan.Height}p{limitingPlan.Fps}, {limitingPlan.Rating} (under {SizeMath.BytesToMb(req.LimitBytes):0.#} MB).");
            if (folderWarning != null) sb.Append(" " + folderWarning);
            sb.Append($" {SizeMath.BytesToMb(landedSize):0.0} MB.");

            Log.Info($"Clip saved: {savedPath} ({landedSize} bytes, {duration:0.00}s, reencoded={reEncoded}, shortened={shortened}, limit={req.LimitBytes})");
            return new SaveOutcome(true, savedPath, fullPath, null, sb.ToString(), duration, landedSize, reEncoded, shortened, replaced, req.LimitBytes)
            { };
        }
        catch (Exception ex)
        {
            Log.Error("Clip save failed", ex);
            return new SaveOutcome(false, null, null, "Failed", "The clip could not be saved: " + ex.Message, 0, 0, false, false, false, req.LimitBytes);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch (Exception ex) { Log.Debug($"Temp cleanup: {ex.Message}"); }
        }
    }

    /// <summary>RAM-buffered segments are written to temp files so FFmpeg can read them like disk segments.</summary>
    private static List<SegmentInfo> Materialize(IReadOnlyList<SegmentInfo> picked, string work)
    {
        var result = new List<SegmentInfo>(picked.Count);
        foreach (var s in picked)
        {
            if (s.Data != null)
            {
                var p = Path.Combine(work, $"ram_{s.Index:000000}.mkv");
                File.WriteAllBytes(p, s.Data);
                result.Add(new SegmentInfo { Index = s.Index, Path = p, DurationSeconds = s.DurationSeconds, SizeBytes = s.SizeBytes, CreatedUtc = s.CreatedUtc });
            }
            else result.Add(s);
        }
        return result;
    }

    /// <summary>Drop fully trimmed segments and compute the start offset inside the first kept segment.</summary>
    public static (List<SegmentInfo> Segments, double Inpoint) ApplyTrim(IReadOnlyList<SegmentInfo> segments, double trimFromStart)
    {
        var list = new List<SegmentInfo>();
        double remaining = Math.Max(0, trimFromStart);
        double inpoint = 0;
        for (int i = 0; i < segments.Count; i++)
        {
            if (remaining >= segments[i].DurationSeconds - 0.01)
            {
                remaining -= segments[i].DurationSeconds;
                continue;
            }
            if (list.Count == 0) inpoint = remaining;
            list.Add(segments[i]);
            remaining = 0;
        }
        if (list.Count == 0 && segments.Count > 0)
        {
            inpoint = Math.Max(0, segments[^1].DurationSeconds - 0.5);
            list.Add(segments[^1]);
        }
        return (list, inpoint);
    }

    public static string WriteConcatList(string workDir, IReadOnlyList<SegmentInfo> segments, double firstInpoint)
    {
        var listPath = Path.Combine(workDir, "list.txt");
        var sb = new StringBuilder("ffconcat version 1.0\n");
        for (int i = 0; i < segments.Count; i++)
        {
            var p = segments[i].Path.Replace("\\", "/").Replace("'", "'\\''");
            sb.Append("file '").Append(p).Append("'\n");
            if (i == 0 && firstInpoint > 0.02)
                sb.Append("inpoint ").Append(firstInpoint.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
        }
        File.WriteAllText(listPath, sb.ToString(), new UTF8Encoding(false));
        return listPath;
    }

    public static List<string> ConcatArgs(string listPath, string outPath) => new()
    {
        "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
        "-f", "concat", "-safe", "0", "-i", listPath,
        "-map", "0:v:0?", "-map", "0:a:0?",
        "-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", outPath,
    };

    public static List<string> EncodeArgs(string listPath, string outPath, int w, int h, int fps, int kbps, SaveRequest req, int audioKbps = 128)
    {
        var a = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "concat", "-safe", "0", "-i", listPath };
        a.AddRange(new[] { "-vf", $"scale={w}:{h}:flags=bicubic,fps={fps}", "-map", "0:v:0?", "-map", "0:a:0?" });
        CaptureArgs.AddEncoder(a, req.Encoder, kbps, req.Threads);
        a.AddRange(new[]
        {
            "-c:a", "aac", "-b:a", $"{audioKbps}k", "-ar", "48000", "-ac", "2",
            "-movflags", "+faststart", "-shortest", outPath,
        });
        return a;
    }
}
