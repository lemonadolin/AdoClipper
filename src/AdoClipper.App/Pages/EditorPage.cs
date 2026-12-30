using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AdoClipper.App;

/// <summary>Built-in editor: trim and cut (including the middle), merge, crop, speed, captions, blur, zoom, GIF and PNG export.</summary>
public sealed class EditorPage : UserControl, IPage
{
    public static string? PendingFile;

    private readonly List<string> _sources = new();
    private readonly List<MediaInfo> _infos = new();
    private EditorState _state = new();
    private readonly Stack<EditorState> _undo = new();
    private readonly Stack<EditorState> _redo = new();

    private double _playhead;
    private bool _playing;
    private double _in, _out;
    private double _sourceDuration;

    private readonly Image _preview = new() { Stretch = Stretch.Uniform, Width = 620, Height = 349 };
    private readonly Border _previewHolder;
    private readonly TextBlock _timeText = Ui.Txt("00:00.0 / 00:00.0", "muted small");
    private readonly TextBlock _fileName = Ui.Txt("No clip open", "h3");
    private readonly TextBlock _exportInfo = Ui.Txt("", "muted small");
    private readonly TextBlock _status = Ui.Txt("", "small");
    private readonly TextBlock _rangeInfo = Ui.Txt("", "muted small");
    private readonly StackPanel _rangeList = new() { Spacing = 6 };
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly Image _wave = new() { Height = 64, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, Value = 0 };
    private readonly ComboBox _mode = new() { ItemsSource = new[] { "Precise (frame accurate)", "Fast (no re-encode, snaps to keyframes)" }, SelectedIndex = 0, Width = 260 };
    private readonly CheckBox _limitOn = new() { Content = "Keep export under a size limit" };
    private readonly TextBox _limitMb = new() { Width = 80, Text = "25" };
    private readonly ComboBox _cropPreset = new() { ItemsSource = new[] { "No crop (full frame)", "Vertical 9:16 (for phones)", "Square 1:1", "Custom…" }, SelectedIndex = 0, Width = 220 };
    private readonly TextBox _cropW = new() { Width = 64, Text = "0" }, _cropH = new() { Width = 64, Text = "0" }, _cropX = new() { Width = 64, Text = "0" }, _cropY = new() { Width = 64, Text = "0" };
    private readonly ComboBox _speed = new() { ItemsSource = new[] { "0.5x slow motion", "0.75x", "1x normal", "1.5x", "2x speed up" }, SelectedIndex = 2, Width = 180 };
    private static readonly double[] Speeds = { 0.5, 0.75, 1.0, 1.5, 2.0 };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 2, Value = 1, Width = 200 };
    private readonly TextBox _fadeIn = new() { Width = 64, Text = "0" }, _fadeOut = new() { Width = 64, Text = "0" };
    private readonly TextBox _capText = new() { Watermark = "Caption text", Width = 220 }, _capStart = new() { Width = 60, Text = "0" }, _capEnd = new() { Width = 60, Text = "3" };
    private readonly TextBox _blurX = new() { Width = 54, Text = "0" }, _blurY = new() { Width = 54, Text = "0" }, _blurW = new() { Width = 54, Text = "300" }, _blurH = new() { Width = 54, Text = "80" }, _blurStart = new() { Width = 54, Text = "0" }, _blurEnd = new() { Width = 54, Text = "5" };
    private readonly TextBox _zoomStart = new() { Width = 54, Text = "0" }, _zoomEnd = new() { Width = 54, Text = "3" }, _zoomFactor = new() { Width = 54, Text = "1.4" };
    private readonly DispatcherTimer _playTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _frameDebounce = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private string? _pendingFramePath;
    private int _frameSerial;

    public EditorPage()
    {
        _previewHolder = new Border
        {
            Width = 620, Height = 349, CornerRadius = new CornerRadius(18), ClipToBounds = true,
            Background = Pal.Brush(Pal.Current.Panel2), Child = _preview,
        };
        _status.Classes.Add("butter");
        _seek.ValueChanged += (_, _) =>
        {
            if (Math.Abs(_seek.Value - _playhead) > 0.001 && !_playing) { _playhead = _seek.Value; RequestFrame(); UpdateTime(); }
        };
        _frameDebounce.Tick += (_, _) => { _frameDebounce.Stop(); _ = LoadPreviewFrameAsync(); };
        _playTimer.Tick += (_, _) => TickPlay();
        _cropPreset.SelectionChanged += (_, _) => ApplyCropPreset();
        _volume.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) { _state.Volume = _volume.Value; OnStateChanged(); } };
        _speed.SelectionChanged += (_, _) => { _state.Speed = Speeds[Math.Clamp(_speed.SelectedIndex, 0, Speeds.Length - 1)]; OnStateChanged(); };

        // Transport.
        var transport = Ui.Wrap(6, 4,
            Ui.Btn("Open clip…", "ghost small", async () => await OpenFilePickerAsync()),
            Ui.Btn("Merge another clip…", "ghost small", async () => await MergeFilePickerAsync(), "Join another clip after this one"),
            Ui.Btn("Undo", "ghost small", Undo), Ui.Btn("Redo", "ghost small", Redo), _timeText);

        var previewCol = Ui.Col(8, Ui.Row(8, _fileName), _previewHolder,
            Ui.Row(6,
                Ui.Btn("Step back", "ghost small", () => StepFrame(-1), "Step one frame back"),
                Ui.Btn("Play / Pause", "primary small", () => { _playing = !_playing; if (_playing) _playTimer.Start(); else _playTimer.Stop(); }, "Play or pause the preview (Space)"),
                Ui.Btn("Step fwd", "ghost small", () => StepFrame(1), "Step one frame forward"),
                Ui.Btn("Clear preview jobs", "ghost small", ClearPreviewJobs, "Stop preview decoding to save memory and CPU")),
            _seek,
            Ui.Row(6, Ui.Btn("Set In at playhead (I)", "ghost small", () => { _in = Math.Min(_playhead, _out - 0.1); _in = Math.Max(0, _in); SyncRangeUi(); }),
                      Ui.Btn("Set Out at playhead (O)", "ghost small", () => { _out = Math.Max(_playhead, _in + 0.1); _out = Math.Min(_sourceDuration, _out); SyncRangeUi(); }),
                      _rangeInfo),
            Ui.Txt("The preview shows small frames, so it stays light. Use the timeline and the In/Out buttons to cut.", "muted small"));

        // Cut panel.
        var cutPanel = Ui.Card(Ui.Col(8,
            Ui.Txt("Cut and keep", "h3"),
            Ui.Txt("Set In and Out, then keep the selection or cut it out. Cuts in the middle work too.", "muted small"),
            Ui.Wrap(6, 6,
                Ui.Btn("Keep only selection", "small", KeepOnlySelection),
                Ui.Btn("Cut out selection (Delete)", "small", CutOutSelection),
                Ui.Btn("Split at playhead", "small", SplitAtPlayhead),
                Ui.Btn("Reset to full clip", "ghost small", ResetRanges)),
            _rangeList), "card2");

        // Look panel.
        var lookPanel = Ui.Card(Ui.Col(8,
            Ui.Txt("Look and sound", "h3"),
            Ui.Row(8, Ui.Txt("Crop:", "muted small"), _cropPreset),
            Ui.Row(6, Ui.Txt("w", "muted small"), _cropW, Ui.Txt("h", "muted small"), _cropH, Ui.Txt("x", "muted small"), _cropX, Ui.Txt("y", "muted small"), _cropY, Ui.Btn("Apply crop", "small", ApplyCustomCrop)),
            Ui.Row(8, Ui.Txt("Speed:", "muted small"), _speed),
            Ui.Row(8, Ui.Txt("Volume:", "muted small"), _volume, Ui.Btn("Fade in s", "ghost small", () => ApplyFades())),
            Ui.Row(6, Ui.Txt("Fade in (s):", "muted small"), _fadeIn, Ui.Txt("out (s):", "muted small"), _fadeOut),
            Ui.Row(6, _capText, Ui.Txt("from", "muted small"), _capStart, Ui.Txt("to", "muted small"), _capEnd, Ui.Btn("Add caption", "small", AddCaption)),
            Ui.Txt("Text captions are drawn in the exported video.", "muted small"),
            Ui.Row(6, Ui.Txt("Blur box x,y,w,h from,to:", "muted small"), _blurX, _blurY, _blurW, _blurH, _blurStart, _blurEnd, Ui.Btn("Add blur box", "small", AddBlur)),
            Ui.Row(6, Ui.Txt("Zoom from,to,factor:", "muted small"), _zoomStart, _zoomEnd, _zoomFactor, Ui.Btn("Add zoom", "small", AddZoom)),
            Ui.Btn("Clear look extras", "ghost small", ClearExtras)), "card2");

        // Export panel.
        var exportPanel = Ui.Card(Ui.Col(8,
            Ui.Txt("Export as a new file", "h3"),
            Ui.Txt("Your original clip is never changed.", "muted small"),
            _mode,
            Ui.Row(8, _limitOn, _limitMb, Ui.Txt("MB", "muted small")),
            _exportInfo,
            Ui.Wrap(8, 8,
                Ui.Btn("Export video", "primary", async () => await ExportAsync()),
                Ui.Btn("Export GIF", "small", async () => await ExportGifAsync()),
                Ui.Btn("Save frame as PNG", "small", async () => await ExportPngAsync()),
                Ui.Btn("Find the clip", "ghost small", OpenExported)),
            _status), "card2");
        _limitOn.IsCheckedChanged += (_, _) => UpdateEstimate();

        // Preview on top, then the panels at full width so no control is squeezed on smaller windows.
        var panels = Ui.Col(10, cutPanel, lookPanel, exportPanel);
        panels.Margin = new Thickness(0, 0, 6, 0);

        var timeline = Ui.Card(Ui.Col(6, Ui.Txt("Timeline", "h3"), new ScrollViewer { Content = _strip, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Height = 78 }, _wave,
            Ui.Txt("The strip shows small frames of the clip; the pink wave is the sound.", "muted small")), "card2");

        var root = Ui.Col(10, transport, previewCol, panels, timeline);
        root.Margin = new Thickness(0, 0, 4, 10);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };

        AttachedToVisualTree += async (_, _) =>
        {
            var pending = PendingFile; PendingFile = null;
            if (pending != null) await OpenAsync(pending);
            else if (_sources.Count == 0) await TryOpenMostRecentAsync();
        };
        DetachedFromVisualTree += (_, _) => _playTimer.Stop();
    }

    private void ClearExtras()
    {
        PushUndo();
        _state.Crop = null; _state.Captions.Clear(); _state.BlurBoxes.Clear(); _state.Zooms.Clear(); _state.FadeInSeconds = 0; _state.FadeOutSeconds = 0; _state.Volume = 1; _state.Speed = 1;
        _cropPreset.SelectedIndex = 0; _speed.SelectedIndex = 2; _volume.Value = 1; _fadeIn.Text = "0"; _fadeOut.Text = "0";
        OnStateChanged();
    }

    // ---------- Opening ----------

    private async Task OpenFilePickerAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open a clip or recording", AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Videos") { Patterns = new[] { "*.mp4", "*.mkv", "*.mov" } } },
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (path != null) await OpenAsync(path);
        }
        catch (Exception ex) { Services.Report("Could not open the picker: " + ex.Message, true); }
    }

    private async Task MergeFilePickerAsync()
    {
        if (_sources.Count == 0) { await OpenFilePickerAsync(); return; }
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Pick another clip to join after this one", AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Videos") { Patterns = new[] { "*.mp4", "*.mkv", "*.mov" } } },
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (path == null) return;
            var info = await Ffprobe.ProbeAsync(path);
            if (info == null || !info.HasVideo) { Services.Report("That file could not be read as a video.", true); return; }
            PushUndo();
            int idx = _sources.Count;
            _sources.Add(path); _infos.Add(info);
            _state.Sources.Add(path);
            _state.Ranges.Add(new MediaRange(idx, 0, info.DurationSeconds));
            Services.Report($"Added \"{Path.GetFileName(path)}\" after the first clip. Export to join them.", false);
            OnStateChanged();
        }
        catch (Exception ex) { Services.Report("Could not merge: " + ex.Message, true); }
    }

    private async Task TryOpenMostRecentAsync()
    {
        try
        {
            var s = Services.Settings;
            var item = LibraryService.Scan(new[] { s.EffectiveClipsFolder, s.EffectiveRecordingsFolder }).OrderByDescending(i => i.ModifiedUtc).FirstOrDefault();
            if (item != null) await OpenAsync(item.Path);
        }
        catch (Exception ex) { Log.Debug($"Editor auto-open: {ex.Message}"); }
    }

    public async Task OpenAsync(string path)
    {
        try
        {
            if (!File.Exists(path)) { Services.Report("That file is not there any more.", true); return; }
            var info = await Ffprobe.ProbeAsync(path);
            if (info == null || !info.HasVideo) { Services.Report("That file could not be read as a video.", true); return; }
            _playTimer.Stop(); _playing = false;
            _sources.Clear(); _infos.Clear(); _undo.Clear(); _redo.Clear();
            _sources.Add(path); _infos.Add(info);
            _state = new EditorState { Sources = { path }, Ranges = { new MediaRange(0, 0, info.DurationSeconds) } };
            _sourceDuration = info.DurationSeconds;
            _playhead = 0; _in = 0; _out = info.DurationSeconds;
            _fileName.Text = Path.GetFileName(path);
            _cropPreset.SelectedIndex = 0; _speed.SelectedIndex = 2; _volume.Value = 1; _fadeIn.Text = "0"; _fadeOut.Text = "0";
            _capText.Text = ""; _blurX.Text = "0"; _blurY.Text = "0";
            if (info.Width > 0) { _blurW.Text = (info.Width / 3).ToString(); _blurH.Text = Math.Max(40, info.Height / 8).ToString(); }
            _seek.Maximum = Math.Max(0.1, info.DurationSeconds);
            _limitMb.Text = Services.Settings.Clip.SizeLimitMB.ToString("0.#");
            _limitOn.IsChecked = Services.Settings.Clip.SizeLimitEnabled;
            _status.Text = $"Opened {info.Width}x{info.Height}, {info.Fps:0.#} fps, {Naming.FormatDuration(info.DurationSeconds)}. Original file is untouched.";
            OnStateChanged();
            RequestFrame();
            _ = BuildTimelineAsync(path);
        }
        catch (Exception ex) { Services.Report("Could not open the clip: " + ex.Message, true); }
    }

    private async Task BuildTimelineAsync(string path)
    {
        try
        {
            _strip.Children.Clear();
            if (_infos.Count == 0) return;
            var info = _infos[0];
            var cache = Path.Combine(Services.Paths.TempDir, "editor_timeline");
            var frames = await new EditorService().ExtractTimelineAsync(path, 0, info.DurationSeconds, 10, 96, cache);
            if (!Dispatcher.UIThread.CheckAccess()) await Dispatcher.UIThread.InvokeAsync(() => FillStrip(frames)); else FillStrip(frames);
            var wave = await new EditorService().ExtractWaveformAsync(path, cache, 900, 64);
            if (wave != null) await Dispatcher.UIThread.InvokeAsync(() => _wave.Source = LoadBitmap(wave));
        }
        catch (Exception ex) { Log.Debug($"Timeline: {ex.Message}"); }
    }

    private void FillStrip(List<string> frames)
    {
        _strip.Children.Clear();
        foreach (var f in frames)
        {
            var bmp = LoadBitmap(f);
            if (bmp != null) _strip.Children.Add(new Image { Source = bmp, Width = 92, Height = 52, Stretch = Stretch.UniformToFill });
        }
    }

    // ---------- Preview ----------

    private void RequestFrame()
    {
        if (_sources.Count == 0) return;
        _frameDebounce.Stop();
        _frameDebounce.Start();
    }

    private async Task LoadPreviewFrameAsync()
    {
        if (_sources.Count == 0) return;
        try
        {
            int serial = Interlocked.Increment(ref _frameSerial);
            var src = _sources[0];
            double t = Math.Clamp(_playhead, 0, Math.Max(0, _sourceDuration - 0.05));
            var outPath = Path.Combine(Services.Paths.TempDir, "editor_frame.jpg");
            var tmp = Path.Combine(Services.Paths.TempDir, $"editor_frame_{serial}.jpg");
            var args = new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", t.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "-i", src, "-frames:v", "1", "-vf", "scale=620:-2:flags=bilinear", "-q:v", "6", "-threads", "2", tmp };
            var r = await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 10_000);
            if (serial != _frameSerial) { try { File.Delete(tmp); } catch { } return; } // a newer request won
            if (!r.Ok || !File.Exists(tmp)) return;
            using var fs = File.OpenRead(tmp);
            var bmp = new Bitmap(fs);
            await Dispatcher.UIThread.InvokeAsync(() => { _preview.Source = bmp; });
            try { File.Delete(tmp); } catch { }
        }
        catch (Exception ex) { Log.Debug($"Preview frame: {ex.Message}"); }
    }

    private void ClearPreviewJobs()
    {
        _frameSerial++;
        _frameDebounce.Stop();
        try
        {
            foreach (var f in Directory.GetFiles(Services.Paths.TempDir, "editor_frame*.jpg")) { try { File.Delete(f); } catch { } }
        }
        catch { }
        _status.Text = "Preview jobs cleared.";
    }

    private void StepFrame(double dir)
    {
        if (_sources.Count == 0) return;
        double fps = _infos[0].Fps > 0 ? _infos[0].Fps : 30;
        _playhead = Math.Clamp(_playhead + dir / fps, 0, Math.Max(0, _sourceDuration - 0.01));
        _seek.Value = _playhead;
        UpdateTime(); RequestFrame();
    }

    private void TickPlay()
    {
        if (!_playing || _sources.Count == 0) return;
        _playhead += 0.25 * Math.Max(0.25, _state.Speed);
        if (_playhead >= _sourceDuration - 0.05) { _playhead = Math.Max(0, _sourceDuration - 0.05); _playing = false; _playTimer.Stop(); }
        _seek.Value = _playhead;
        UpdateTime(); RequestFrame();
    }

    private void UpdateTime()
    {
        double outDur = SimpleDuration();
        _timeText.Text = $"{Fmt(_playhead)} / {Fmt(_sourceDuration)}  ·  export ≈ {Fmt(outDur)}";
        _rangeInfo.Text = $"In {Fmt(_in)} · Out {Fmt(_out)}";
    }

    private static string Fmt(double s) => TimeSpan.FromSeconds(Math.Max(0, s)).ToString(s >= 3600 ? @"h\:mm\:ss" : @"mm\:ss\.f");

    // ---------- Edits ----------

    private void PushUndo()
    {
        _undo.Push(_state.Clone());
        _redo.Clear();
        if (_undo.Count > 40)
        {
            var keep = _undo.Reverse().TakeLast(40).Reverse().ToList();
            _undo.Clear(); foreach (var k in keep) _undo.Push(k);
        }
    }

    private void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(_state.Clone());
        _state = _undo.Pop();
        SyncFromState();
    }

    private void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(_state.Clone());
        _state = _redo.Pop();
        SyncFromState();
    }

    private void SyncFromState()
    {
        _speed.SelectedIndex = Math.Max(0, Array.FindIndex(Speeds, s => Math.Abs(s - _state.Speed) < 0.01));
        _volume.Value = Math.Clamp(_state.Volume, 0, 2);
        _fadeIn.Text = _state.FadeInSeconds.ToString("0.#");
        _fadeOut.Text = _state.FadeOutSeconds.ToString("0.#");
        OnStateChanged();
    }

    private void ResetRanges()
    {
        if (_sources.Count == 0) return;
        PushUndo();
        _state.Ranges.Clear();
        for (int i = 0; i < _sources.Count; i++) _state.Ranges.Add(new MediaRange(i, 0, _infos[i].DurationSeconds));
        _in = 0; _out = _sourceDuration;
        OnStateChanged();
    }

    private void KeepOnlySelection()
    {
        if (_sources.Count == 0) return;
        if (_out - _in < 0.2) { _status.Text = "Selection is too short."; return; }
        PushUndo();
        _state.Ranges.Clear();
        _state.Ranges.Add(new MediaRange(0, _in, _out));
        OnStateChanged();
    }

    private void CutOutSelection()
    {
        if (_sources.Count == 0 || _state.Ranges.Count == 0) return;
        if (_out - _in < 0.2) { _status.Text = "Set In and Out first (or select a range in the list)."; return; }
        PushUndo();
        var result = new List<MediaRange>();
        foreach (var r in _state.Ranges)
        {
            if (r.SourceIndex != 0) { result.Add(r); continue; }
            // Remove the overlap with [in, out].
            double s = r.Start, e = r.End == 0 ? _sourceDuration : r.End;
            if (_out <= s || _in >= e) { result.Add(r); continue; }
            if (_in > s + 0.05) result.Add(new MediaRange(0, s, Math.Min(_in, e)));
            if (_out < e - 0.05) result.Add(new MediaRange(0, Math.Max(_out, s), e));
        }
        _state.Ranges = result;
        OnStateChanged();
    }

    private void SplitAtPlayhead()
    {
        if (_state.Ranges.Count == 0) return;
        int idx = _state.Ranges.FindIndex(r => r.SourceIndex == 0 && _playhead > r.Start + 0.05 && _playhead < (r.End == 0 ? _sourceDuration : r.End) - 0.05);
        if (idx < 0) { _status.Text = "Move the playhead inside a kept range to split it."; return; }
        PushUndo();
        var r = _state.Ranges[idx];
        double e = r.End == 0 ? _sourceDuration : r.End;
        _state.Ranges[idx] = new MediaRange(0, r.Start, _playhead);
        _state.Ranges.Insert(idx + 1, new MediaRange(0, _playhead, e));
        OnStateChanged();
    }

    private void RemoveRange(int index)
    {
        if (index < 0 || index >= _state.Ranges.Count || _state.Ranges.Count <= 1) return;
        PushUndo();
        _state.Ranges.RemoveAt(index);
        OnStateChanged();
    }

    private void SelectRange(MediaRange r)
    {
        if (r.SourceIndex != 0) return;
        _in = r.Start; _out = r.End == 0 ? _sourceDuration : r.End;
        _playhead = Math.Clamp(_in, 0, _sourceDuration);
        _seek.Value = _playhead;
        UpdateTime(); RequestFrame(); SyncRangeUi();
    }

    private void SyncRangeUi() => UpdateTime();

    private void ApplyCropPreset()
    {
        if (_infos.Count == 0) return;
        int w = _infos[0].Width, h = _infos[0].Height;
        if (w <= 0 || h <= 0) return;
        int cw = w, ch = h, cx = 0, cy = 0;
        switch (_cropPreset.SelectedIndex)
        {
            case 0: _state.Crop = null; OnStateChanged(); UpdateCropBoxes(); return;
            case 1: ch = h; cw = Even((int)Math.Round(h * 9.0 / 16.0)); cx = (w - cw) / 2; cy = 0; break;
            case 2: ch = Math.Min(w, h); cw = ch; cx = (w - cw) / 2; cy = (h - ch) / 2; break;
            default: UpdateCropBoxes(); return;
        }
        PushUndo();
        _state.Crop = new CropRect(Even(cw), Even(ch), Even(cx), Even(cy));
        UpdateCropBoxes();
        OnStateChanged();
    }

    private static int Even(int v) => v % 2 == 0 ? v : v - 1;

    private void UpdateCropBoxes()
    {
        if (_state.Crop != null)
        {
            _cropW.Text = _state.Crop.Width.ToString(); _cropH.Text = _state.Crop.Height.ToString();
            _cropX.Text = _state.Crop.X.ToString(); _cropY.Text = _state.Crop.Y.ToString();
        }
        else if (_infos.Count > 0) { _cropW.Text = _infos[0].Width.ToString(); _cropH.Text = _infos[0].Height.ToString(); _cropX.Text = "0"; _cropY.Text = "0"; }
    }

    private void ApplyCustomCrop()
    {
        if (_infos.Count == 0) return;
        if (!int.TryParse(_cropW.Text, out var w) || !int.TryParse(_cropH.Text, out var h) || !int.TryParse(_cropX.Text, out var x) || !int.TryParse(_cropY.Text, out var y)) { _status.Text = "Crop values must be whole numbers."; return; }
        int sw = _infos[0].Width, sh = _infos[0].Height;
        w = Even(Math.Clamp(w, 16, sw)); h = Even(Math.Clamp(h, 16, sh)); x = Even(Math.Clamp(x, 0, sw - w)); y = Even(Math.Clamp(y, 0, sh - h));
        PushUndo();
        _state.Crop = new CropRect(w, h, x, y);
        _cropPreset.SelectedIndex = 3;
        OnStateChanged();
    }

    private void ApplyFades()
    {
        _state.FadeInSeconds = ParseDouble(_fadeIn.Text, 0, 0, 30);
        _state.FadeOutSeconds = ParseDouble(_fadeOut.Text, 0, 0, 30);
        OnStateChanged();
    }

    private static double ParseDouble(string? s, double fallback, double min, double max)
        => double.TryParse((s ?? "").Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, min, max) : fallback;

    private void AddCaption()
    {
        var text = _capText.Text?.Trim();
        if (string.IsNullOrEmpty(text)) { _status.Text = "Type the caption text first."; return; }
        PushUndo();
        _state.Captions.Add(new Caption(text!, ParseDouble(_capStart.Text, 0, 0, 1e6), ParseDouble(_capEnd.Text, 3, 0.1, 1e6), 0.5, 0.86));
        _status.Text = "Caption added. It shows in the exported video.";
        OnStateChanged();
    }

    private void AddBlur()
    {
        PushUndo();
        _state.BlurBoxes.Add(new BlurBox((int)ParseDouble(_blurX.Text, 0, 0, 100000), (int)ParseDouble(_blurY.Text, 0, 0, 100000), (int)ParseDouble(_blurW.Text, 300, 8, 100000), (int)ParseDouble(_blurH.Text, 80, 8, 100000), ParseDouble(_blurStart.Text, 0, 0, 1e6), ParseDouble(_blurEnd.Text, 5, 0.1, 1e6)));
        _status.Text = "Blur box added. It hides that area in the exported video.";
        OnStateChanged();
    }

    private void AddZoom()
    {
        PushUndo();
        _state.Zooms.Add(new ZoomMoment(ParseDouble(_zoomStart.Text, 0, 0, 1e6), ParseDouble(_zoomEnd.Text, 3, 0.1, 1e6), ParseDouble(_zoomFactor.Text, 1.4, 1.0, 3.0)));
        _status.Text = "Zoom added. It shows in the exported video.";
        OnStateChanged();
    }

    private double SimpleDuration()
    {
        if (_infos.Count == 0) return 0;
        double sum = 0;
        foreach (var r in _state.Ranges)
        {
            if (r.SourceIndex < 0 || r.SourceIndex >= _infos.Count) continue;
            double e = r.End <= 0 ? _infos[r.SourceIndex].DurationSeconds : Math.Min(r.End, _infos[r.SourceIndex].DurationSeconds);
            sum += Math.Max(0, e - r.Start);
        }
        return _state.Speed > 0 ? sum / _state.Speed : sum;
    }

    private void OnStateChanged()
    {
        // Range list UI.
        _rangeList.Children.Clear();
        for (int i = 0; i < _state.Ranges.Count; i++)
        {
            var r = _state.Ranges[i]; int idx = i;
            double e = r.End <= 0 && r.SourceIndex < _infos.Count ? _infos[r.SourceIndex].DurationSeconds : r.End;
            var label = $"#{i + 1} · {Path.GetFileNameWithoutExtension(_sources.ElementAtOrDefault(r.SourceIndex) ?? "clip")} · {Fmt(r.Start)} to {Fmt(e)} ({Fmt(e - r.Start)})";
            _rangeList.Children.Add(Ui.Row(6,
                Ui.Btn(label, "ghost small", () => SelectRange(r), "Click to select this range as In/Out"),
                Ui.Btn("Remove", "ghost small", () => RemoveRange(idx), "Remove this range from the export")));
        }
        if (_state.Ranges.Count == 0) _rangeList.Children.Add(Ui.Txt("Every part is cut away. Use Undo or Reset to full clip.", "coral small"));
        var extras = new List<string>();
        if (_state.Crop != null) extras.Add($"crop {_state.Crop.Width}x{_state.Crop.Height}");
        if (Math.Abs(_state.Speed - 1) > 0.001) extras.Add($"speed {_state.Speed:0.##}x");
        if (_state.Captions.Count > 0) extras.Add($"{_state.Captions.Count} caption(s)");
        if (_state.BlurBoxes.Count > 0) extras.Add($"{_state.BlurBoxes.Count} blur box(es)");
        if (_state.Zooms.Count > 0) extras.Add($"{_state.Zooms.Count} zoom(s)");
        if (_state.FadeInSeconds > 0 || _state.FadeOutSeconds > 0) extras.Add($"fades {_state.FadeInSeconds:0.#}/{_state.FadeOutSeconds:0.#} s");
        _rangeInfo.Text = $"In {Fmt(_in)} · Out {Fmt(_out)}" + (extras.Count > 0 ? " · " + string.Join(", ", extras) : "");
        UpdateEstimate();
        UpdateTime();
    }

    private void UpdateEstimate()
    {
        if (_infos.Count == 0) { _exportInfo.Text = ""; return; }
        double dur = SimpleDuration();
        bool limit = _limitOn.IsChecked == true;
        var src = _infos[0];
        double srcBitrateKbps = src.DurationSeconds > 0 ? src.SizeBytes * 8.0 / src.DurationSeconds / 1000.0 : 4000;
        string approx = $"{SizeMath.BytesToMb((long)(srcBitrateKbps * 1000 / 8 * dur)):0.0} MB";
        string mode = _mode.SelectedIndex == 1 && !EditorService.NeedsReEncode(_state) ? "Fast copy" : "Re-encode";
        if (limit && double.TryParse(_limitMb.Text, out var mb) && mb > 0)
        {
            var plan = SizeMath.Plan(SizeMath.MbToBytes(mb), Math.Max(0.2, dur), Services.Settings.Clip.Priority, src.Width, src.Height, (int)Math.Round(src.Fps));
            _exportInfo.Text = $"Output {Fmt(dur)} · {mode} · under {mb:0.#} MB · about {plan.Height}p{plan.Fps}, {plan.Rating} ({plan.VideoKbps} kbps video). Estimated size: up to {mb:0.#} MB.";
        }
        else _exportInfo.Text = $"Output {Fmt(dur)} · {mode} · no size limit. Estimated size: about {approx}.";
    }

    // ---------- Export ----------

    private string NewOutputPath(string ext)
    {
        var s = Services.Settings;
        var (folder, _) = Naming.ResolveFolder(s.EffectiveClipsFolder, s.Subfolders, "Edited", DateTime.Now);
        var name = Naming.BuildFileName("{game}_{date}_{time}_{duration}_edited", "Edited", DateTime.Now, SimpleDuration(), ext);
        return Naming.UniquePath(folder, name);
    }

    private EditorExportOptions BuildOptions(string finalPath) => new()
    {
        Mode = _mode.SelectedIndex == 1 ? EditorExportMode.Fast : EditorExportMode.Precise,
        OutputPath = finalPath, LimitBytes = _limitOn.IsChecked == true && double.TryParse(_limitMb.Text, out var mb) && mb > 0 ? SizeMath.MbToBytes(mb) : 0,
        Priority = Services.Settings.Clip.Priority, Threads = Services.Settings.Performance.FfmpegThreads, Encoder = Services.Controller.Encoder.Chosen, FontFile = SessionController.FindFont(),
    };

    private string? _lastExport;

    private async Task ExportAsync()
    {
        if (_sources.Count == 0) { _status.Text = "Open a clip first."; return; }
        if (_state.Ranges.Count == 0) { _status.Text = "Nothing left to export: every part is cut away."; return; }
        _playTimer.Stop(); _playing = false;
        _status.Text = "Exporting… this can take a little while.";
        var outPath = NewOutputPath(".mp4");
        var res = await new EditorService().ExportAsync(_state, _infos, BuildOptions(outPath), new Progress<string>(m => Dispatcher.UIThread.Post(() => _status.Text = m)));
        _status.Text = res.Message + (res.Success ? $" Saved to {res.Path}" : "");
        _lastExport = res.Path;
        if (res.Success) Services.Main?.ShowToast(res.Message, false);
        else Services.Main?.ShowToast(res.Message, true);
    }

    private async Task ExportGifAsync()
    {
        if (_sources.Count == 0) return;
        var svc = new EditorService();
        var range = _out - _in >= 0.2 ? new MediaRange(0, _in, _out) : (_state.Ranges.FirstOrDefault() ?? new MediaRange(0, 0, Math.Min(3, _sourceDuration)));
        if (range.End - range.Start > 15) range = range with { End = range.Start + 15 };
        var outPath = NewOutputPath(".gif");
        _status.Text = "Making the GIF…";
        var res = await svc.ExportGifAsync(_state, _infos, new[] { range }, outPath, 400, 12);
        _lastExport = res.Path;
        _status.Text = res.Success ? "GIF saved: " + res.Path : res.Message;
        Services.Main?.ShowToast(res.Success ? "GIF saved." : res.Message, !res.Success);
    }

    private async Task ExportPngAsync()
    {
        if (_sources.Count == 0) return;
        var outPath = NewOutputPath(".png");
        _status.Text = "Saving the frame…";
        var res = await new EditorService().ExportStillAsync(_state, _infos, _sources[0], _playhead, outPath);
        _lastExport = res.Path;
        _status.Text = res.Success ? "Frame saved: " + res.Path : res.Message;
        Services.Main?.ShowToast(res.Success ? "Frame saved as PNG." : res.Message, !res.Success);
    }

    private void OpenExported()
    {
        if (_lastExport == null || !File.Exists(_lastExport)) { _status.Text = "Nothing exported yet."; return; }
        try
        {
            if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{_lastExport}\"") { UseShellExecute = true });
            else System.Diagnostics.Process.Start("xdg-open", new[] { Path.GetDirectoryName(_lastExport)! });
        }
        catch (Exception ex) { _status.Text = "Could not open the folder: " + ex.Message; }
    }

    public bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.I: _in = Math.Clamp(_playhead, 0, Math.Max(0, _out - 0.1)); SyncRangeUi(); return true;
            case Key.O: _out = Math.Clamp(_playhead, _in + 0.1, _sourceDuration); SyncRangeUi(); return true;
            case Key.Space: _playing = !_playing; if (_playing) _playTimer.Start(); else _playTimer.Stop(); return true;
            case Key.Delete: CutOutSelection(); return true;
            case Key.Left: StepFrame(-1); return true;
            case Key.Right: StepFrame(1); return true;
            default: return false;
        }
    }

    public void Refresh() { UpdateEstimate(); }

    private static Bitmap? LoadBitmap(string path)
    {
        try { using var fs = File.OpenRead(path); return new Bitmap(fs); } catch { return null; }
    }
}
