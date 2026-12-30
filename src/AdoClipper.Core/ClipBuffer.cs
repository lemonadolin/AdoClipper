using System.Text.RegularExpressions;

namespace AdoClipper.Core;

public sealed class SegmentInfo
{
    public int Index { get; init; }
    public string Path { get; set; } = "";
    public double DurationSeconds { get; set; }
    public long SizeBytes { get; set; }
    public DateTime CreatedUtc { get; init; }
    /// <summary>Set only when the buffer is kept in RAM (optional mode).</summary>
    public byte[]? Data { get; set; }
}

/// <summary>
/// Rolling buffer of short segments written by the capture process. Disk by default; optional RAM mode
/// keeps the same rolling window in memory with a hard byte cap.
/// </summary>
public sealed class SegmentBuffer : IAsyncDisposable
{
    private static readonly Regex SegRegex = new(@"^seg_(\d{6})\.mkv$", RegexOptions.Compiled);
    private static readonly Regex RunRegex = new(@"^run_(\d{3})$", RegexOptions.Compiled);
    private readonly object _gate = new();
    private readonly List<SegmentInfo> _segments = new();
    private readonly HashSet<int> _probedFailures = new();
    private readonly string _dir;
    private int _run;
    private readonly bool _inRam;
    private readonly long _ramCapBytes;
    private readonly long _maxDiskBytes;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    public int WindowSeconds { get; }
    public int SegmentSeconds { get; }
    public bool InRam => _inRam;
    public string DirPath => _dir;

    public SegmentBuffer(string dir, int windowSeconds, int segmentSeconds, long maxDiskBytes = 0, bool inRam = false, long ramCapBytes = 0)
    {
        _dir = dir;
        WindowSeconds = windowSeconds;
        SegmentSeconds = segmentSeconds;
        _inRam = inRam;
        _ramCapBytes = ramCapBytes;
        _maxDiskBytes = maxDiskBytes;
    }

    /// <summary>
    /// Each capture run writes into its own run_NNN folder, so a crash restart never overwrites older segments.
    /// </summary>
    public string NewRunPattern()
    {
        _run++;
        var runDir = Path.Combine(_dir, $"run_{_run:000}");
        Directory.CreateDirectory(runDir);
        return Path.Combine(runDir, "seg_%06d.mkv");
    }

    public static SegmentBuffer Create(AppPaths paths, AppSettings s, string name = "clip")
    {
        var dir = Path.Combine(paths.BufferDir, name);
        // The rolling window bounds the buffer size; the disk guard pauses capture when free space runs low.
        long diskCap = 0;
        bool inRam = !s.Clip.BufferOnDisk;
        return new SegmentBuffer(dir, s.ClipWindowSeconds, s.Clip.SegmentSeconds, diskCap, inRam, (long)s.Clip.RamBufferCapMB * SizeMath.BytesPerMB);
    }

    public void ResetDirectory()
    {
        try
        {
            if (Directory.Exists(_dir))
                foreach (var d in Directory.GetDirectories(_dir, "run_*")) TryDeleteDir(d);
            Directory.CreateDirectory(_dir);
        }
        catch (Exception ex) { Log.Warn($"Could not clear the buffer folder: {ex.Message}"); }
        lock (_gate) { _segments.Clear(); _probedFailures.Clear(); _run = 0; }
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            foreach (var f in Directory.GetFiles(dir, "seg_*.mkv")) TryDelete(f);
            Directory.Delete(dir, true);
        }
        catch (Exception ex) { Log.Debug($"Buffer dir cleanup: {ex.Message}"); }
    }

    public void Start()
    {
        ResetDirectory();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await PollOnceAsync(); } catch (Exception ex) { Log.Warn($"Buffer poll: {ex.Message}"); }
                try { await Task.Delay(350, ct); } catch (OperationCanceledException) { break; }
            }
        }, ct);
    }

    public async Task StopAsync()
    {
        if (_cts != null) { try { _cts.Cancel(); } catch { } }
        if (_loop != null) { try { await _loop; } catch { } }
        _cts?.Dispose(); _cts = null; _loop = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    public int Count { get { lock (_gate) return _segments.Count; } }
    public IReadOnlyList<SegmentInfo> Snapshot() { lock (_gate) return _segments.ToList(); }
    public int NewestIndex { get { lock (_gate) return _segments.Count == 0 ? -1 : _segments[^1].Index; } }
    public double TotalDuration { get { lock (_gate) return _segments.Sum(s => s.DurationSeconds); } }
    public long TotalBytes { get { lock (_gate) return _segments.Sum(s => s.SizeBytes); } }
    public int LastRawFileIndex { get; private set; } = -1;

    /// <summary>Scan the buffer folder. The newest file is still being written, so it is probed only after a newer one appears.</summary>
    public async Task PollOnceAsync()
    {
        if (!Directory.Exists(_dir)) return;
        var parsed = new List<(int Index, string Path, long Size)>();
        foreach (var runDir in Directory.GetDirectories(_dir))
        {
            var rm = RunRegex.Match(Path.GetFileName(runDir));
            if (!rm.Success || !int.TryParse(rm.Groups[1].Value, out var runNo)) continue;
            foreach (var f in Directory.GetFiles(runDir, "seg_*.mkv"))
            {
                var m = SegRegex.Match(Path.GetFileName(f));
                if (m.Success && int.TryParse(m.Groups[1].Value, out var idx))
                    parsed.Add((runNo * 100000 + idx, f, new FileInfo(f).Length));
            }
        }
        if (parsed.Count == 0) return;
        parsed.Sort((a, b) => a.Index.CompareTo(b.Index));
        int newestFileIndex = parsed[^1].Index;
        LastRawFileIndex = newestFileIndex;

        foreach (var (idx, path, size) in parsed)
        {
            if (idx >= newestFileIndex) continue; // still being written
            bool known; lock (_gate) known = _segments.Any(s => s.Index == idx) || _probedFailures.Contains(idx);
            if (known) continue;
            var dur = await Ffprobe.DurationAsync(path);
            if (dur <= 0) { lock (_gate) _probedFailures.Add(idx); continue; }
            var seg = new SegmentInfo { Index = idx, Path = path, DurationSeconds = dur, SizeBytes = size, CreatedUtc = File.GetCreationTimeUtc(path) };

            if (_inRam)
            {
                // Move completed segment into memory, then remove the temp file from disk.
                try
                {
                    var bytes = await File.ReadAllBytesAsync(path);
                    seg.Data = bytes;
                    TryDelete(path);
                }
                catch (Exception ex) { Log.Warn($"Could not read segment {idx} into RAM: {ex.Message}"); continue; }
            }
            lock (_gate) _segments.Add(seg);
            Prune();
        }

        // A segment that failed probing once (file not completely flushed yet) is retried on the next poll
        lock (_gate) _probedFailures.RemoveWhere(i => i < newestFileIndex - 1);
    }

    private void Prune()
    {
        lock (_gate)
        {
            // kind: 0=keep, 1=normal, 2=favorite (never auto-deleted)
            _segments.Sort((a, b) => a.Index.CompareTo(b.Index));
            double limit = WindowSeconds + SegmentSeconds;
            while (_segments.Count > 1 && _segments.Sum(s => s.DurationSeconds) > limit)
            {
                DropOldestUnlocked();
            }
            if (_inRam && _ramCapBytes > 0)
            {
                while (_segments.Count > 1 && _segments.Sum(s => s.SizeBytes) > _ramCapBytes) DropOldestUnlocked();
            }
            if (!_inRam && _maxDiskBytes > 0)
            {
                while (_segments.Count > 1 && _segments.Sum(s => s.SizeBytes) > _maxDiskBytes) DropOldestUnlocked();
            }
        }
    }

    private void DropOldestUnlocked()
    {
        var old = _segments[0];
        _segments.RemoveAt(0);
        old.Data = null;
        if (!string.IsNullOrEmpty(old.Path)) TryDelete(old.Path);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) { Log.Debug($"Buffer delete failed for {Path.GetFileName(path)}: {ex.Message}"); }
    }

    /// <summary>Segments covering the last <paramref name="seconds"/>, oldest first. Fewer if less footage exists.</summary>
    public IReadOnlyList<SegmentInfo> GetLatest(double seconds)
    {
        lock (_gate)
        {
            if (_segments.Count == 0) return Array.Empty<SegmentInfo>();
            return TakeFromEnd(seconds, _segments.Count - 1);
        }
    }

    /// <summary>Segments ending at a fixed segment (used by "grab more" so the clip end never moves).</summary>
    public IReadOnlyList<SegmentInfo> GetEndingAt(int anchorIndex, double seconds)
    {
        lock (_gate)
        {
            int pos = _segments.FindLastIndex(s => s.Index <= anchorIndex);
            if (pos < 0) return Array.Empty<SegmentInfo>();
            return TakeFromEnd(seconds, pos);
        }
    }

    private IReadOnlyList<SegmentInfo> TakeFromEnd(double seconds, int endPos)
    {
        var picked = new List<SegmentInfo>();
        double sum = 0;
        for (int i = endPos; i >= 0; i--)
        {
            picked.Add(_segments[i]);
            sum += _segments[i].DurationSeconds;
            if (sum >= seconds) break;
        }
        picked.Reverse();
        return picked;
    }

    /// <summary>Wait until at least one complete segment is available (or timeout).</summary>
    public async Task<bool> WaitForFirstSegmentAsync(int timeoutMs = 10_000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Count > 0) return true;
            await Task.Delay(150);
        }
        return Count > 0;
    }

    public double AvailableSeconds { get { lock (_gate) return _segments.Sum(s => s.DurationSeconds); } }
}
