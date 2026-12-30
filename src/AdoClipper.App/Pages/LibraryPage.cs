using System.Diagnostics;
using AdoClipper.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AdoClipper.App;

/// <summary>Clip library and recordings list. Thumbnails load lazily only for cards that are actually on screen.</summary>
public sealed class LibraryPage : UserControl, IPage
{
    private readonly string _kind; // "clip" or "recording"
    private readonly TextBox _search = new() { Watermark = "Search by name, game or tag…", Width = 280 };
    private readonly ComboBox _sort = new() { Width = 150, ItemsSource = new[] { "Newest first", "Oldest first", "Largest first", "Longest first", "Name A-Z" }, SelectedIndex = 0 };
    private readonly CheckBox _favOnly = new() { Content = "Favorites only" };
    private readonly WrapPanel _grid = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _empty = new() { TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(30) };
    private List<ClipItem> _items = new();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public LibraryPage(string kind)
    {
        _kind = kind;
        _count.Classes.Add("muted");
        _empty.Classes.Add("muted");
        _search.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Reload(); };
        _sort.SelectionChanged += (_, _) => Reload();
        _favOnly.IsCheckedChanged += (_, _) => Reload();

        var toolbar = Ui.Wrap(10, 8,
            _search, _sort, _favOnly, _count,
            Ui.Btn("Refresh", "ghost small", Reload),
            Ui.Btn(Services.Controller.Settings.EffectiveClipsFolder, "ghost small", () => OpenFolder(Services.Controller.Settings.EffectiveClipsFolder), "Open the clips folder"));

        Control extra = _kind == "recording" ? BuildRecorderBar() : new Border { IsVisible = false };
        var libCol = Ui.Col(12, extra, toolbar, _empty, _grid);
        libCol.Margin = new Thickness(0, 4, 6, 12);
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = libCol,
        };
        AttachedToVisualTree += (_, _) => Reload();
    }

    private Control BuildRecorderBar()
    {
        var c = Services.Controller;
        var timer = Ui.Txt("", "strong", 16);
        var bar = Ui.Card(Ui.Row(12,
            Ui.Icon("record", 20, "Coral"),
            Ui.Col(2, Ui.Txt("Record Mode", "h3"), timer),
            Ui.Btn("Start / Stop", "cyan", async () => { try { await Services.Controller.ToggleRecordAsync(); Refresh(); } catch (Exception ex) { Services.Report(ex.Message, true); } }, "Start or stop a recording (default key F7)"),
            Ui.Btn("Pause / Resume", "ghost", async () => { var rc = Services.Controller; if (rc.IsRecording) { if (rc.IsRecordingPaused) await rc.ResumeRecordingAsync(); else await rc.PauseRecordingAsync(); } Refresh(); }),
            Ui.Btn("Bookmark", "ghost", () => Services.Controller.Bookmark(), "Add a bookmark at this moment (default key F6)")), "card2");
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) =>
        {
            var rc = Services.Controller;
            timer.Text = rc.IsRecording ? (rc.IsRecordingPaused ? "Paused" : $"Recording · {MainWindow.FormatElapsed(rc.Records.ElapsedSeconds)} · {SizeMath.BytesToMb(rc.Records.CurrentBytes()):0.0} MB") : "Not recording";
        };
        AttachedToVisualTree += (_, _) => t.Start();
        DetachedFromVisualTree += (_, _) => t.Stop();
        return bar;
    }

    public void Refresh() => Reload();

    private void Reload()
    {
        var s = Services.Settings;
        var folders = new[] { s.EffectiveClipsFolder, s.EffectiveRecordingsFolder };
        var all = LibraryService.Scan(folders);
        string sort = _sort.SelectedIndex switch { 1 => "oldest", 2 => "largest", 3 => "longest", 4 => "name", _ => "newest" };
        _items = LibraryService.ApplyFilter(all, _search.Text, _kind, sort, _favOnly.IsChecked == true);
        _grid.Children.Clear();
        _count.Text = _items.Count == 1 ? "1 item" : $"{_items.Count} items";
        _empty.IsVisible = _items.Count == 0;
        _empty.Text = _kind == "recording"
            ? "No recordings yet. Switch to Record Mode on Home, press Start, and your full recordings will appear here."
            : "No clips here yet. Press your save key in Clip Mode and your clips will show up in this library. You can also move files into the clips folder and press Refresh.";
        int count = Math.Min(_items.Count, 300); // rendering cap keeps memory small even with huge libraries
        for (int i = 0; i < count; i++) _grid.Children.Add(BuildCard(_items[i]));
    }

    private Control BuildCard(ClipItem it)
    {
        var p = Pal.Current;
        var img = new Image { Width = 240, Height = 136, Stretch = Stretch.UniformToFill };
        var holder = new Border
        {
            Width = 240, Height = 136, CornerRadius = new CornerRadius(14), ClipToBounds = true,
            Background = Pal.Brush(p.Panel2), Child = img,
        };
        var loading = Ui.Txt("Loading…", "muted small");
        loading.HorizontalAlignment = HorizontalAlignment.Center; loading.VerticalAlignment = VerticalAlignment.Center;
        var holderGrid = new Grid { Children = { holder, loading } };

        var card = new Border
        {
            Width = 268, CornerRadius = new CornerRadius(20), Padding = new Thickness(14), Background = Pal.Brush(p.Panel),
            BoxShadow = BoxShadows.Parse("0 6 18 0 #33000000"), Margin = new Thickness(0, 0, 12, 12),
        };
        card.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(170), Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
        };
        card.PointerEntered += (_, _) => { if (Services.AnimationsOn) card.RenderTransform = new TranslateTransform(0, -3); };
        card.PointerExited += (_, _) => { card.RenderTransform = new TranslateTransform(0, 0); };

        // Lazy thumbnail: only load when the card is attached to the visible tree.
        bool started = false;
        holderGrid.AttachedToVisualTree += async (_, _) =>
        {
            if (started) return; started = true;
            var path = await Services.Controller.Thumbs.GetAsync(it.Path, it.DurationSeconds);
            if (path != null && File.Exists(path))
            {
                try
                {
                    using var fs = File.OpenRead(path);
                    var bmp = new Bitmap(fs);
                    await Dispatcher.UIThread.InvokeAsync(() => { img.Source = bmp; loading.IsVisible = false; it.ThumbnailPath = path; });
                }
                catch (Exception ex) { Log.Debug($"Card thumb: {ex.Message}"); }
            }
            else await Dispatcher.UIThread.InvokeAsync(() => loading.Text = "No preview");
        };

        // Hover preview: alternate between two small frames.
        DispatcherTimer? hover = null;
        int hoverFrame = 0;
        Bitmap? frameB = null;
        holderGrid.PointerEntered += async (_, _) =>
        {
            if (!Services.AnimationsOn || it.DurationSeconds < 2) return;
            try
            {
                var tmp = Path.Combine(Services.Paths.TempDir, "hover_" + Math.Abs(it.Path.GetHashCode()) + ".jpg");
                if (!File.Exists(tmp))
                {
                    var args = new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", (it.DurationSeconds * 0.6).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), "-i", it.Path, "-frames:v", "1", "-vf", "scale=480:-2", "-q:v", "7", "-threads", "2", tmp };
                    await ProcessRunner.RunAsync(FfmpegLocator.Ffmpeg, args, 10_000);
                }
                if (!File.Exists(tmp)) return;
                using var fs = File.OpenRead(tmp);
                var b2 = new Bitmap(fs);
                hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
                hover.Tick += (_, _) =>
                {
                    hoverFrame++;
                    img.Source = hoverFrame % 2 == 1 ? b2 : (it.ThumbnailPath != null && File.Exists(it.ThumbnailPath) ? LoadBitmap(it.ThumbnailPath) : null);
                };
                hover.Start();
            }
            catch (Exception ex) { Log.Debug($"Hover preview: {ex.Message}"); }
        };
        holderGrid.PointerExited += (_, _) => { hover?.Stop(); hover = null; };

        string path = it.Path;
        var title = Ui.Txt(it.DisplayName, "strong");
        title.TextTrimming = TextTrimming.CharacterEllipsis; title.MaxWidth = 240;
        var meta = Ui.Txt($"{it.DurationText} · {it.SizeText}" + (it.ResolutionText != "" ? $" · {it.ResolutionText}" : ""), "muted small");
        var sub = Ui.Txt($"{(string.IsNullOrWhiteSpace(it.Game) ? "" : it.Game + " · ")}{it.DateText}", "muted small");
        var chips = Ui.Wrap(6, 4, Ui.Chip(it.Kind == "recording" ? "Recording" : "Clip", it.Kind == "recording" ? "Cyan" : "Pink"));
        if (it.LimitExempt) chips.Children.Add(Ui.Chip("Full quality · not size-limited", "Lavender"));
        else if (!string.IsNullOrWhiteSpace(it.Rating)) chips.Children.Add(Ui.Chip(it.Rating, "Mint"));
        if (it.Favorite) chips.Children.Add(Ui.Chip("Favorite", "Butter"));
        if (it.Tags.Count > 0) chips.Children.Add(Ui.Chip("#" + string.Join(" #", it.Tags.Take(2)), "Lavender"));

        var row1 = Ui.Wrap(6, 6,
            Ui.Btn(it.Favorite ? "Unfavorite" : "Favorite", "ghost small", () => { ToggleFavorite(it); }),
            Ui.Btn("Rename", "ghost small", () => Rename(it)),
            Ui.Btn("Delete", "ghost small", () => Delete(it)),
            Ui.Btn("Open in editor", "primary small", () => { EditorPage.PendingFile = path; Services.OnNavigate?.Invoke("Editor"); }));
        var row2 = Ui.Wrap(6, 6,
            Ui.Btn("Show in folder", "ghost small", () => ShowInFolder(path)),
            Ui.Btn("Copy file", "ghost small", () => CopyFile(path)),
            Ui.Btn("Add tag", "ghost small", () => AddTag(it)));

        var panel = Ui.Col(7, holderGrid, title, meta, sub, chips, row1, row2);
        card.Child = panel;

        // Drag the clip out to another app (Discord, Explorer, a browser chat…).
        Point start = default; bool dragging = false;
        card.PointerPressed += (_, e) => { if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) start = e.GetPosition(card); };
        card.PointerMoved += async (_, e) =>
        {
            if (dragging || !e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            var now = e.GetPosition(card);
            if (Math.Abs(now.X - start.X) + Math.Abs(now.Y - start.Y) < 18) return;
            dragging = true;
            try
            {
                var top = TopLevel.GetTopLevel(card);
                if (top == null) return;
                var file = await top.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
                if (file == null) return;
                var data = new DataObject();
                data.Set(DataFormats.Files, new IStorageItem[] { file });
                await DragDrop.DoDragDrop(e, data, DragDropEffects.Copy);
            }
            catch (Exception ex) { Log.Debug($"Drag out: {ex.Message}"); dragging = false; }
        };
        return card;
    }

    private static Bitmap? LoadBitmap(string path)
    {
        try { using var fs = File.OpenRead(path); return new Bitmap(fs); } catch { return null; }
    }

    private static void ToggleFavorite(ClipItem it)
    {
        var meta = ClipMeta.Read(it.Path) ?? new ClipMetadata { Game = it.Game, DurationSeconds = it.DurationSeconds, Kind = it.Kind };
        meta.Favorite = !meta.Favorite;
        ClipMeta.Write(it.Path, meta);
        Services.Main?.Navigate(Services.Main.CurrentPage);
    }

    private async void Rename(ClipItem it)
    {
        var name = await PromptAsync("Rename clip", "New name (without the file extension)", it.DisplayName);
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            var dir = Path.GetDirectoryName(it.Path)!;
            var ext = Path.GetExtension(it.Path);
            var clean = Naming.SanitizeFileName(name!.Trim());
            var newPath = Naming.UniquePath(dir, clean + ext);
            File.Move(it.Path, newPath);
            var side = ClipMeta.SidecarPath(it.Path);
            if (File.Exists(side)) File.Move(side, ClipMeta.SidecarPath(newPath), true);
            var meta = ClipMeta.Read(newPath) ?? new ClipMetadata();
            if (meta.FullQualityCopy != null && File.Exists(meta.FullQualityCopy)) meta.FullQualityCopy = null;
            ClipMeta.Write(newPath, meta);
            Services.Report("Renamed. The clip details were kept.", false);
            Reload();
        }
        catch (Exception ex) { Services.Report("Could not rename the clip: " + ex.Message, true); }
    }

    private async void AddTag(ClipItem it)
    {
        var tag = await PromptAsync("Add a tag", "Tag (for example: funny, clutch, bug)", "");
        if (string.IsNullOrWhiteSpace(tag)) return;
        var meta = ClipMeta.Read(it.Path) ?? new ClipMetadata { Game = it.Game, DurationSeconds = it.DurationSeconds, Kind = it.Kind };
        var clean = Naming.SanitizeFileName(tag!.Trim()).Replace('_', '-').ToLowerInvariant();
        if (!meta.Tags.Contains(clean)) meta.Tags.Add(clean);
        ClipMeta.Write(it.Path, meta);
        Reload();
    }

    private async void Delete(ClipItem it)
    {
        var yes = await ConfirmAsync("Delete this clip?", $"\"{it.DisplayName}\" will be moved to the Recycle Bin (on Windows). You can restore it from there if you change your mind.");
        if (!yes) return;
        try
        {
            var meta = ClipMeta.Read(it.Path);
            SafeDelete.File(it.Path, Services.Settings.RecycleDeletedFiles);
            var side = ClipMeta.SidecarPath(it.Path);
            if (File.Exists(side)) SafeDelete.File(side, Services.Settings.RecycleDeletedFiles);
            if (meta?.FullQualityCopy != null && File.Exists(meta.FullQualityCopy))
            {
                var fqSide = ClipMeta.SidecarPath(meta.FullQualityCopy);
                SafeDelete.File(meta.FullQualityCopy, Services.Settings.RecycleDeletedFiles);
                if (File.Exists(fqSide)) SafeDelete.File(fqSide, Services.Settings.RecycleDeletedFiles);
            }
            Reload();
        }
        catch (Exception ex) { Services.Report("Could not delete the clip: " + ex.Message, true); }
    }

    private void ShowInFolder(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { "-R", path });
            else Process.Start("xdg-open", new[] { Path.GetDirectoryName(path)! });
        }
        catch (Exception ex) { Services.Report("Could not open the folder: " + ex.Message, true); }
    }

    private async void CopyFile(string path)
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            var file = top != null ? await top.StorageProvider.TryGetFileFromPathAsync(new Uri(path)) : null;
            if (top?.Clipboard != null && file != null)
            {
                await top.Clipboard.SetFilesAsync(new IStorageItem[] { file });
                Services.Report("Clip copied. Paste it into your chat.", false);
            }
            else Services.Report("Could not copy the file. Use \"Show in folder\" and copy it there.", true);
        }
        catch (Exception ex) { Services.Report("Could not copy the file: " + ex.Message, true); }
    }

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            else Process.Start("xdg-open", new[] { folder });
        }
        catch (Exception ex) { Services.Report("Could not open the folder: " + ex.Message, true); }
    }

    // ---------- Small dialogs ----------

    public static async Task<string?> PromptAsync(string title, string label, string initial)
    {
        var owner = Services.Main;
        string? result = null;
        var box = new TextBox { Text = initial, Width = 400 };
        var w = new Window
        {
            Title = title, Width = 480, Height = 230, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = Ui.Card(Ui.Col(12, Ui.Txt(title, "h2"), Ui.Txt(label, "muted"), box,
                Ui.Row(10, Ui.Btn("Cancel", "ghost", () => { }), Ui.Btn("OK", "primary", () => { result = box.Text ?? ""; }))), "card", new Thickness(16)),
        };
        var ok = w.Content as Border;
        // Wire buttons by rebuilding the row closures with proper window reference.
        w.Content = Ui.Card(Ui.Col(12, Ui.Txt(title, "h2"), Ui.Txt(label, "muted"), box,
            Ui.Row(10, Ui.Btn("Cancel", "ghost", () => w.Close()), Ui.Btn("OK", "primary", () => { result = box.Text ?? ""; w.Close(); }))), "card", new Thickness(16));
        if (owner != null) await w.ShowDialog(owner); else w.Show();
        return result;
    }

    public static async Task<bool> ConfirmAsync(string title, string message)
    {
        var owner = Services.Main;
        bool result = false;
        var w = new Window
        {
            Title = title, Width = 480, Height = 240, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        w.Content = Ui.Card(Ui.Col(12, Ui.Txt(title, "h2"), Ui.Txt(message, "muted"),
            Ui.Row(10, Ui.Btn("Cancel", "ghost", () => w.Close()), Ui.Btn("Yes, do it", "primary", () => { result = true; w.Close(); }))), "card", new Thickness(16));
        if (owner != null && owner.IsVisible) await w.ShowDialog(owner); else w.Show();
        return result;
    }
}
