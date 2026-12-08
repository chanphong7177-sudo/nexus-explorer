using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace NexusExplorer.ViewModels;

/// <summary>
/// Right-hand details and preview pane: describes the selection, or the current folder when nothing
/// is selected. For a single file or folder it also loads a rich preview (image, text, PDF, media,
/// archive or folder contents) in the background, a short moment after the selection settles.
/// </summary>
public sealed partial class InspectorViewModel : ObservableObject
{
    /// <summary>Wait this long after the selection changes before loading a preview, so arrowing through a folder stays fast.</summary>
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(140);

    private readonly IPreviewService _previews;
    private readonly ISettingsService _settings;
    private readonly DispatcherQueueTimer _previewTimer;
    private FileBrowserViewModel? _browser;
    private CancellationTokenSource? _previewCts;
    private FileItem? _pendingPreviewItem;
    private string? _previewKey;
    private int _baseRowCount;

    public InspectorViewModel(IPreviewService previews, ISettingsService settings)
    {
        _previews = previews;
        _settings = settings;
        _previewTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _previewTimer.Interval = PreviewDelay;
        _previewTimer.IsRepeating = false;
        _previewTimer.Tick += (_, _) => _ = LoadPreviewAsync();

        Title = string.Empty;
        Subtitle = string.Empty;
        Glyph = "\uE8B7";
        ModeLabel = string.Empty;
        AccentBrush = FileVisuals.Brush(FileCategory.Folder);
        TintBrush = FileVisuals.TintBrush(FileCategory.Folder);
        Preview = NoPreview.Instance;
        PdfPageText = string.Empty;
    }

    public ObservableCollection<MetadataRow> Rows { get; } = [];

    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty] public partial string Subtitle { get; set; }
    [ObservableProperty] public partial string Glyph { get; set; }
    [ObservableProperty] public partial string ModeLabel { get; set; }
    [ObservableProperty] public partial SolidColorBrush AccentBrush { get; set; }
    [ObservableProperty] public partial SolidColorBrush TintBrush { get; set; }
    [ObservableProperty] public partial bool IsSample { get; set; }
    [ObservableProperty] public partial bool IsLive { get; set; }

    /// <summary>The current preview. <see cref="NoPreview"/> shows the large type glyph instead.</summary>
    [ObservableProperty] public partial PreviewContent Preview { get; set; }

    [ObservableProperty] public partial bool IsPreviewLoading { get; set; }

    // PDF paging
    [ObservableProperty] public partial ImageSource? PdfPageImage { get; set; }
    [ObservableProperty] public partial uint PdfPageIndex { get; set; }
    [ObservableProperty] public partial string PdfPageText { get; set; }
    [ObservableProperty] public partial bool IsPdfPageLoading { get; set; }

    /// <summary>Start audio and video previews without pressing play.</summary>
    public bool AutoPlayMedia => _settings.Current.AutoPlayMediaPreview;

    public void Attach(FileBrowserViewModel? browser)
    {
        if (ReferenceEquals(_browser, browser))
        {
            Refresh();
            return;
        }

        if (_browser is not null)
        {
            _browser.SelectionChanged -= OnBrowserChanged;
            _browser.Navigated -= OnBrowserNavigated;
        }

        _browser = browser;
        if (_browser is not null)
        {
            _browser.SelectionChanged += OnBrowserChanged;
            _browser.Navigated += OnBrowserNavigated;
        }

        Refresh();
    }

    private void OnBrowserChanged(object? sender, EventArgs e) => Refresh();
    private void OnBrowserNavigated(object? sender, Location e) => Refresh();

    public void Refresh()
    {
        Rows.Clear();
        if (_browser is null)
        {
            SchedulePreview(null);
            return;
        }

        var selection = _browser.SelectedItems;
        if (selection.Count == 1)
        {
            DescribeItem(selection[0]);
            SchedulePreview(selection[0].Model);
        }
        else if (selection.Count > 1)
        {
            DescribeMany(selection);
            SchedulePreview(null);
        }
        else
        {
            DescribeLocation(_browser);
            SchedulePreview(null);
        }

        _baseRowCount = Rows.Count;
        if (_previewKey is not null && Preview is { Details.Count: > 0 } current && !IsPreviewLoading)
        {
            AppendDetails(current);
        }
    }

    // ----- Preview ------------------------------------------------------------------------------

    private static string KeyFor(FileItem item) => $"{item.FullPath}|{item.DateModified?.UtcTicks}|{item.SizeBytes}";

    private void SchedulePreview(FileItem? item)
    {
        var wantsPreview = item is { IsSample: false, Kind: FileItemKind.File or FileItemKind.Folder };
        var key = wantsPreview ? KeyFor(item!) : null;

        // Live reloads re-create the item objects: keep the preview if it is the same file, unchanged.
        if (key is not null && key == _previewKey)
        {
            return;
        }

        _previewTimer.Stop();
        _previewCts?.Cancel();
        _previewCts = null;
        _previewKey = key;
        _pendingPreviewItem = wantsPreview ? item : null;
        PdfPageImage = null;
        PdfPageText = string.Empty;

        if (!wantsPreview)
        {
            IsPreviewLoading = false;
            Preview = NoPreview.Instance;
            return;
        }

        IsPreviewLoading = true;
        Preview = NoPreview.Instance;
        _previewTimer.Start();
    }

    private async Task LoadPreviewAsync()
    {
        if (_pendingPreviewItem is not { } item)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var key = _previewKey;
        try
        {
            var content = await _previews.GetPreviewAsync(item, cts.Token);
            if (cts.IsCancellationRequested || key != _previewKey)
            {
                return;
            }

            Preview = content;
            IsPreviewLoading = false;
            AppendDetails(content);

            if (content is PdfPreview pdf)
            {
                await ShowPdfPageAsync(pdf, 0);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts))
            {
                IsPreviewLoading = false;
            }
        }
    }

    private void AppendDetails(PreviewContent content)
    {
        // Rows from the preview (dimensions, duration, ...) go before the trailing "Data source" row.
        while (Rows.Count > _baseRowCount)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }

        var insertAt = Rows.Count > 0 && Rows[^1].Label == "Data source" ? Rows.Count - 1 : Rows.Count;
        foreach (var row in content.Details)
        {
            if (!Rows.Any(r => r.Label == row.Label))
            {
                Rows.Insert(insertAt++, row);
            }
        }
    }

    [RelayCommand]
    private Task NextPdfPage() => Preview is PdfPreview pdf && PdfPageIndex + 1 < pdf.PageCount ? ShowPdfPageAsync(pdf, PdfPageIndex + 1) : Task.CompletedTask;

    [RelayCommand]
    private Task PreviousPdfPage() => Preview is PdfPreview pdf && PdfPageIndex > 0 ? ShowPdfPageAsync(pdf, PdfPageIndex - 1) : Task.CompletedTask;

    private async Task ShowPdfPageAsync(PdfPreview pdf, uint index)
    {
        var token = _previewCts?.Token ?? CancellationToken.None;
        IsPdfPageLoading = true;
        try
        {
            // Render at roughly twice the pane width so text stays sharp on high-DPI screens.
            var width = (uint)Math.Clamp(_settings.Current.InspectorWidth * 2, 400, 1600);
            var image = await _previews.RenderPdfPageAsync(pdf.Document, index, width, token);
            if (!ReferenceEquals(Preview, pdf) || token.IsCancellationRequested)
            {
                return;
            }

            PdfPageImage = image;
            PdfPageIndex = index;
            PdfPageText = $"Page {index + 1:N0} of {pdf.PageCount:N0}";
        }
        finally
        {
            IsPdfPageLoading = false;
        }
    }

    private void DescribeItem(FileItemViewModel vm)
    {
        var item = vm.Model;
        ModeLabel = "Selected item";
        Title = item.Name;
        Subtitle = item.TypeName;
        Glyph = vm.Glyph;
        AccentBrush = vm.AccentBrush;
        TintBrush = vm.TintBrush;
        IsSample = item.IsSample;
        IsLive = !item.IsSample;

        switch (item.Kind)
        {
            case FileItemKind.File:
                Add("Size", $"{Format.Bytes(item.SizeBytes)}  ({item.SizeBytes:N0} bytes)");
                Add("Modified", Format.LongDate(item.DateModified));
                Add("Created", Format.LongDate(item.DateCreated));
                Add("Extension", item.Extension);
                Add("Attributes", item.IsReadOnly ? "Read-only" : "Normal");
                Add("Location", Path.GetDirectoryName(item.FullPath));
                break;
            case FileItemKind.Folder:
                Add("Contents", item.ChildCount is int count ? Format.Count(count, "item") : null);
                Add("Modified", Format.LongDate(item.DateModified));
                Add("Created", Format.LongDate(item.DateCreated));
                Add("Location", Path.GetDirectoryName(item.FullPath));
                break;
            case FileItemKind.Drive:
                Add("Capacity", Format.Bytes(item.SizeBytes));
                Add("Free space", Format.Bytes(item.FreeBytes));
                Add("Used", item.SizeBytes is > 0 && item.FreeBytes is not null ? $"{vm.UsagePercent:0.#}%" : null);
                Add("File system", item.Note);
                Add("Root", item.FullPath);
                break;
            default:
                Add("Path", item.FullPath);
                Add(_browser?.DateColumnHeader ?? "Date", Format.LongDate(item.DateModified));
                Add("Details", item.Note);
                break;
        }

        Add("Data source", item.IsSample ? "Sample data (not on disk)" : "Live (read from this PC)");
    }

    private void DescribeMany(IReadOnlyList<FileItemViewModel> selection)
    {
        var files = selection.Count(i => i.Model.Kind == FileItemKind.File);
        var containers = selection.Count - files;
        var bytes = selection.Where(i => i.Model.Kind == FileItemKind.File).Sum(i => i.Model.SizeBytes ?? 0);

        ModeLabel = "Selection";
        Title = $"{selection.Count:N0} items selected";
        Subtitle = string.Join(", ", new[]
        {
            files > 0 ? Format.Count(files, "file") : null,
            containers > 0 ? Format.Count(containers, "folder") : null,
        }.Where(s => s is not null));
        Glyph = "";
        AccentBrush = FileVisuals.Brush(FileCategory.Drive);
        TintBrush = FileVisuals.TintBrush(FileCategory.Drive);
        IsSample = selection.Any(i => i.IsSample);
        IsLive = !IsSample;

        Add("Files", files.ToString("N0"));
        Add("Folders", containers.ToString("N0"));
        Add("Size of files", bytes > 0 ? Format.Bytes(bytes) : null);
    }

    private void DescribeLocation(FileBrowserViewModel browser)
    {
        var location = browser.CurrentLocation;
        var items = browser.AllItems;
        var files = items.Count(i => i.Model.Kind == FileItemKind.File);
        var bytes = items.Where(i => i.Model.Kind == FileItemKind.File).Sum(i => i.Model.SizeBytes ?? 0);
        var category = FileVisuals.CategoryFor(location);

        ModeLabel = "Current location";
        Title = location.Title;
        Subtitle = location.Kind switch
        {
            LocationKind.Home => "Your workspace",
            LocationKind.ThisPC => "Libraries and drives",
            LocationKind.Recent => "Recently visited locations",
            LocationKind.Favorites => "Pinned locations",
            LocationKind.Drive => "Drive",
            LocationKind.KnownFolder => "Library folder",
            LocationKind.Search => "Search results",
            LocationKind.Duplicates => "Duplicate finder",
            LocationKind.Storage => "Storage analyzer",
            LocationKind.Cleanup => "Cleanup suggestions",
            _ => "File folder",
        };
        Glyph = location.Glyph;
        AccentBrush = FileVisuals.Brush(category);
        TintBrush = FileVisuals.TintBrush(category);
        IsSample = browser.IsSampleData;
        IsLive = !browser.IsSampleData;

        if (location.Kind is LocationKind.Search)
        {
            Add("Search for", location.Query);
            Add("Results", items.Count.ToString("N0"));
        }
        else if (location.Kind is not (LocationKind.Home or LocationKind.Duplicates or LocationKind.Storage or LocationKind.Cleanup))
        {
            Add("Items", items.Count.ToString("N0"));
            if (!location.IsVirtual)
            {
                Add("Folders", (items.Count - files).ToString("N0"));
                Add("Files", files.ToString("N0"));
                Add("Size of files", Format.Bytes(bytes));
            }
        }

        Add(location.IsToolPage ? "Folder" : "Path", location.Path);
        Add("Data source", browser.IsSampleData ? "Sample data (not on disk)" : "Live (read from this PC)");
    }

    private void Add(string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            Rows.Add(new MetadataRow(label, value));
        }
    }
}
