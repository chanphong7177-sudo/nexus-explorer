using Microsoft.UI.Xaml.Media;

namespace NexusExplorer.ViewModels;

/// <summary>Right-hand details panel: describes the selection, or the current folder when nothing is selected.</summary>
public sealed partial class InspectorViewModel : ObservableObject
{
    private FileBrowserViewModel? _browser;

    public InspectorViewModel()
    {
        Title = string.Empty;
        Subtitle = string.Empty;
        Glyph = "";
        ModeLabel = string.Empty;
        AccentBrush = FileVisuals.Brush(FileCategory.Folder);
        TintBrush = FileVisuals.TintBrush(FileCategory.Folder);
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
    [ObservableProperty] public partial bool ShowPreviewNote { get; set; }

    public string PreviewNote => FeatureCatalog.RichPreview.ToolTip;

    public void Attach(FileBrowserViewModel? browser)
    {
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
            return;
        }

        var selection = _browser.SelectedItems;
        if (selection.Count == 1)
        {
            DescribeItem(selection[0]);
        }
        else if (selection.Count > 1)
        {
            DescribeMany(selection);
        }
        else
        {
            DescribeLocation(_browser);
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
        ShowPreviewNote = item.Kind == FileItemKind.File;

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
        ShowPreviewNote = false;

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
            _ => "File folder",
        };
        Glyph = location.Glyph;
        AccentBrush = FileVisuals.Brush(category);
        TintBrush = FileVisuals.TintBrush(category);
        IsSample = browser.IsSampleData;
        IsLive = !browser.IsSampleData;
        ShowPreviewNote = false;

        if (location.Kind != LocationKind.Home)
        {
            Add("Items", items.Count.ToString("N0"));
            if (!location.IsVirtual)
            {
                Add("Folders", (items.Count - files).ToString("N0"));
                Add("Files", files.ToString("N0"));
                Add("Size of files", Format.Bytes(bytes));
            }
        }

        Add("Path", location.Path);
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
