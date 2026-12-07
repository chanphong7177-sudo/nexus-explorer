using Microsoft.UI.Xaml.Media;

namespace NexusExplorer.ViewModels;

/// <summary>One row of the storage analyzer: a direct child of the analyzed folder.</summary>
public sealed partial class StorageRowViewModel(StorageEntry entry) : ObservableObject
{
    public StorageEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public string FullPath => Entry.FullPath;
    public bool IsFolder => Entry.IsFolder;
    public string Glyph => FileVisuals.Glyph(Entry.Category);
    public SolidColorBrush AccentBrush => FileVisuals.Brush(Entry.Category);
    public string SizeText => Format.Bytes(Entry.Bytes);

    public string DetailText => Entry.IsFolder
        ? $"{Format.Count(Entry.Files, "file")}  ·  {Format.Count(Entry.Folders, "folder")}"
        : Format.Date(Entry.Modified);

    /// <summary>Bar length: size relative to the biggest row (0..1), so the biggest bar fills the column.</summary>
    [ObservableProperty]
    public partial double BarFraction { get; set; }

    /// <summary>Share of the whole analyzed folder, e.g. "38.2 %".</summary>
    [ObservableProperty]
    public partial string ShareText { get; set; } = string.Empty;
}

public sealed partial class StorageCategoryViewModel(StorageCategoryTotal total, long grandTotal) : ObservableObject
{
    public string Name => total.Category switch
    {
        FileCategory.Pdf => "PDFs",
        FileCategory.Text => "Text files",
        FileCategory.Code => "Code",
        FileCategory.Audio => "Audio",
        FileCategory.Executable => "Apps",
        FileCategory.Other => "Other files",
        _ => total.Category + "s",
    };

    public string Glyph => FileVisuals.Glyph(total.Category);
    public SolidColorBrush AccentBrush => FileVisuals.Brush(total.Category);
    public string SizeText => Format.Bytes(total.Bytes);
    public string DetailText => Format.Count(total.Files, "file");
    public double Fraction => grandTotal <= 0 ? 0 : (double)total.Bytes / grandTotal;
}

/// <summary>
/// Storage analyzer page: what takes up space in a folder. Rows fill in while the scan runs and
/// stay sorted biggest first; folders drill down into their own analysis.
/// </summary>
public sealed partial class StorageViewModel(string path, IStorageAnalyzer analyzer, ISettingsService settings) : ObservableObject
{
    private CancellationTokenSource? _cts;
    private long _total;

    public string FolderPath { get; } = path;
    public ObservableCollection<StorageRowViewModel> Rows { get; } = [];
    public ObservableCollection<StorageCategoryViewModel> Categories { get; } = [];

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotalText { get; set; } = string.Empty;

    public async Task ScanAsync()
    {
        Cancel();
        var cts = _cts = new CancellationTokenSource();
        Rows.Clear();
        Categories.Clear();
        _total = 0;
        IsScanning = true;
        StatusText = "Measuring folders…";
        TotalText = string.Empty;

        // Progress<T> captures the UI thread, so rows are added there.
        var progress = new Progress<StorageEntry>(entry =>
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }

            Insert(new StorageRowViewModel(entry));
            _total += entry.Bytes;
            Rescale();
            TotalText = Format.Bytes(_total);
        });

        try
        {
            var report = await analyzer.AnalyzeAsync(FolderPath, settings.Current.ShowHiddenItems, progress, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            // Progress callbacks may still be queued; rebuild from the final report so nothing is missing.
            Rows.Clear();
            foreach (var entry in report.Entries)
            {
                Rows.Add(new StorageRowViewModel(entry));
            }

            _total = report.TotalBytes;
            Rescale();
            foreach (var category in report.Categories.Where(c => c.Bytes > 0).Take(8))
            {
                Categories.Add(new StorageCategoryViewModel(category, report.TotalBytes));
            }

            TotalText = Format.Bytes(report.TotalBytes);
            StatusText = $"{Format.Count(report.TotalFiles, "file")} in {Format.Count(report.TotalFolders, "folder")}  ·  {report.Elapsed.TotalSeconds:0.0} s"
                + (report.Inaccessible > 0 ? $"  ·  {Format.Count(report.Inaccessible, "folder")} could not be read" : string.Empty)
                + "  ·  sizes are file sizes, not space on disk";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn’t analyze this folder: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                IsScanning = false;
            }
        }
    }

    public void Cancel() => _cts?.Cancel();

    private void Insert(StorageRowViewModel row)
    {
        var index = 0;
        while (index < Rows.Count && Rows[index].Entry.Bytes >= row.Entry.Bytes)
        {
            index++;
        }

        Rows.Insert(index, row);
    }

    private void Rescale()
    {
        var max = Rows.Count == 0 ? 0 : Rows.Max(r => r.Entry.Bytes);
        foreach (var row in Rows)
        {
            row.BarFraction = max <= 0 ? 0 : (double)row.Entry.Bytes / max;
            row.ShareText = _total <= 0 ? "0 %" : $"{100.0 * row.Entry.Bytes / _total:0.0} %";
        }
    }
}
