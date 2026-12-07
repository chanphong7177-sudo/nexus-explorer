namespace NexusExplorer.ViewModels;

/// <summary>One copy of a duplicated file, with a check box for "delete this copy".</summary>
public sealed partial class DuplicateFileViewModel(FileItem file, DuplicateGroupViewModel group) : ObservableObject
{
    public FileItem File { get; } = file;
    public DuplicateGroupViewModel Group { get; } = group;
    public string Name => File.Name;
    public string FullPath => File.FullPath;
    /// <summary>Path of this copy relative to the scanned folder, e.g. "pics\backup\beach-copy.jpg".</summary>
    public string FolderText => Path.GetRelativePath(Group.RootPath, File.FullPath);
    public string DateText => Format.Date(File.DateModified);

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => Group.NotifyCheckedChanged();
}

/// <summary>A set of files with identical content.</summary>
public sealed partial class DuplicateGroupViewModel : ObservableObject
{
    private readonly DuplicatesViewModel _owner;

    public DuplicateGroupViewModel(DuplicateGroup group, DuplicatesViewModel owner)
    {
        _owner = owner;
        RootPath = owner.FolderPath;
        SizeBytes = group.SizeBytes;
        Glyph = FileVisuals.Glyph(group.Files[0]);
        foreach (var file in group.Files)
        {
            Files.Add(new DuplicateFileViewModel(file, this));
        }
    }

    public long SizeBytes { get; }
    public string Glyph { get; }
    public string RootPath { get; }
    public ObservableCollection<DuplicateFileViewModel> Files { get; } = [];
    public string Title => Files.Count > 0 ? Files[0].Name : string.Empty;
    public string DetailText => $"{Files.Count} copies  ·  {Format.Bytes(SizeBytes)} each  ·  {Format.Bytes(SizeBytes * (Files.Count - 1))} reclaimable";

    /// <summary>True when every copy is checked, which would delete the file entirely.</summary>
    public bool AllChecked => Files.Count > 0 && Files.All(f => f.IsChecked);

    internal void NotifyCheckedChanged()
    {
        OnPropertyChanged(nameof(AllChecked));
        _owner.NotifySelectionChanged();
    }

    internal void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(DetailText));
        OnPropertyChanged(nameof(AllChecked));
    }
}

/// <summary>
/// Duplicate finder page. Scans the folder, lists groups of identical files, and deletes the
/// checked copies to the Recycle Bin. It never deletes every copy of a file.
/// </summary>
public sealed partial class DuplicatesViewModel(
    string path,
    IDuplicateFinder finder,
    IFileOperationService operations,
    INotificationService notifications,
    ISettingsService settings,
    IAppLogger log) : ObservableObject
{
    private CancellationTokenSource? _cts;
    private bool _bulkUpdate;

    public string FolderPath { get; } = path;
    public ObservableCollection<DuplicateGroupViewModel> Groups { get; } = [];

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial bool IsDeleting { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double ProgressValue { get; set; }

    [ObservableProperty]
    public partial bool IsProgressIndeterminate { get; set; } = true;

    public bool HasGroups => Groups.Count > 0;
    public bool ShowNoDuplicates => !IsScanning && Groups.Count == 0 && StatusText.Length > 0;

    public IReadOnlyList<DuplicateFileViewModel> CheckedFiles => Groups.SelectMany(g => g.Files).Where(f => f.IsChecked).ToList();
    public bool HasChecked => Groups.Any(g => g.Files.Any(f => f.IsChecked));

    public string SelectionText
    {
        get
        {
            var files = CheckedFiles;
            return files.Count == 0
                ? "Nothing selected"
                : $"{Format.Count(files.Count, "copy", "copies")} selected  ·  {Format.Bytes(files.Sum(f => f.Group.SizeBytes))}";
        }
    }

    public async Task ScanAsync()
    {
        Cancel();
        var cts = _cts = new CancellationTokenSource();
        Groups.Clear();
        IsScanning = true;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        StatusText = "Listing files…";
        NotifyAll();

        var progress = new Progress<DuplicateScanProgress>(p =>
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }

            switch (p.Stage)
            {
                case DuplicateScanStage.Listing:
                    IsProgressIndeterminate = true;
                    StatusText = $"Listing files…  {p.FilesListed:N0} so far";
                    break;
                case DuplicateScanStage.QuickCompare:
                    IsProgressIndeterminate = p.ToCompare == 0;
                    ProgressValue = p.ToCompare == 0 ? 0 : 100.0 * p.Compared / p.ToCompare;
                    StatusText = $"Comparing {p.ToCompare:N0} files with a matching size…";
                    break;
                case DuplicateScanStage.FullCompare:
                    IsProgressIndeterminate = p.ToCompare == 0;
                    ProgressValue = p.ToCompare == 0 ? 0 : 100.0 * p.Compared / p.ToCompare;
                    StatusText = $"Checking {p.ToCompare:N0} large files byte for byte…  {p.Compared:N0} done";
                    break;
            }
        });

        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            // Empty files are all "identical"; they are noise, so the minimum size is 1 byte.
            var groups = await finder.FindAsync(FolderPath, settings.Current.ShowHiddenItems, 1, progress, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            foreach (var group in groups)
            {
                Groups.Add(new DuplicateGroupViewModel(group, this));
            }

            var reclaimable = groups.Sum(g => g.ReclaimableBytes);
            StatusText = groups.Count == 0
                ? $"No duplicate files found  ·  {started.Elapsed.TotalSeconds:0.0} s"
                : $"{Format.Count(groups.Count, "group")} of identical files  ·  {Format.Bytes(reclaimable)} reclaimable  ·  {started.Elapsed.TotalSeconds:0.0} s";
            log.Info($"Duplicate scan of {FolderPath}: {groups.Count} groups, {reclaimable} bytes reclaimable.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn’t scan this folder: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                IsScanning = false;
                NotifyAll();
            }
        }
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>Checks every copy except the most recently modified one in each group.</summary>
    [RelayCommand]
    private void KeepNewest() => CheckAllBut(g => g.Files.OrderByDescending(f => f.File.DateModified).First());

    /// <summary>Checks every copy except the oldest one in each group.</summary>
    [RelayCommand]
    private void KeepOldest() => CheckAllBut(g => g.Files.OrderBy(f => f.File.DateModified).First());

    /// <summary>Checks every copy except the one with the shortest path (usually the "original").</summary>
    [RelayCommand]
    private void KeepShortestPath() => CheckAllBut(g => g.Files.OrderBy(f => f.FullPath.Length).ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).First());

    [RelayCommand]
    private void ClearChecks() => CheckAllBut(null);

    private void CheckAllBut(Func<DuplicateGroupViewModel, DuplicateFileViewModel>? keep)
    {
        _bulkUpdate = true;
        foreach (var group in Groups)
        {
            var kept = keep?.Invoke(group);
            foreach (var file in group.Files)
            {
                file.IsChecked = keep is not null && !ReferenceEquals(file, kept);
            }
        }

        _bulkUpdate = false;
        NotifySelectionChanged();
    }

    internal void NotifySelectionChanged()
    {
        if (_bulkUpdate)
        {
            return;
        }

        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(SelectionText));
    }

    /// <summary>
    /// Sends the checked copies to the Recycle Bin. Refuses when a group would lose every copy.
    /// The caller confirms with the user first.
    /// </summary>
    public async Task DeleteCheckedAsync()
    {
        if (Groups.FirstOrDefault(g => g.AllChecked) is { } whole)
        {
            notifications.Show("Keep at least one copy", $"Every copy of “{whole.Title}” is selected. Uncheck the one to keep.", NotificationSeverity.Warning);
            return;
        }

        var files = CheckedFiles;
        if (files.Count == 0)
        {
            return;
        }

        IsDeleting = true;
        try
        {
            var result = await operations.DeleteAsync(files.Select(f => f.FullPath).ToList(), useRecycleBin: true);
            if (result.Cancelled)
            {
                return;
            }

            // Drop the copies that are really gone (the user may have skipped some in a shell prompt).
            var removed = 0;
            foreach (var file in files.Where(f => !System.IO.File.Exists(f.FullPath)))
            {
                file.Group.Files.Remove(file);
                file.Group.Refresh();
                removed++;
            }

            foreach (var group in Groups.Where(g => g.Files.Count < 2).ToList())
            {
                Groups.Remove(group);
            }

            if (result.Succeeded)
            {
                notifications.Show($"Moved {Format.Count(removed, "copy", "copies")} to the Recycle Bin", "Restore them from the Recycle Bin if you need them back.", NotificationSeverity.Success);
            }
            else
            {
                notifications.Show("Some copies weren’t deleted", result.Error ?? "Unknown error.", NotificationSeverity.Error);
            }

            StatusText = Groups.Count == 0
                ? "No duplicate files left"
                : $"{Format.Count(Groups.Count, "group")} of identical files  ·  {Format.Bytes(Groups.Sum(g => g.SizeBytes * (g.Files.Count - 1)))} reclaimable";
        }
        finally
        {
            IsDeleting = false;
            NotifyAll();
        }
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(ShowNoDuplicates));
        NotifySelectionChanged();
    }
}
