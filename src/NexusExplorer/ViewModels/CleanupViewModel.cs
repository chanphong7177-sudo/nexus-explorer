using Microsoft.UI.Xaml.Media;

namespace NexusExplorer.ViewModels;

/// <summary>One cleanup suggestion with a check box ("move this to the Recycle Bin").</summary>
public sealed partial class CleanupItemViewModel(CleanupItem item, CleanupViewModel owner) : ObservableObject
{
    public CleanupItem Item { get; } = item;
    public string Name => Item.Name;
    public string FullPath => Item.FullPath;

    /// <summary>Folder of the item relative to the scanned folder ("pics\2019"), or "(top folder)".</summary>
    public string FolderText
    {
        get
        {
            var parent = Path.GetDirectoryName(Item.FullPath);
            if (parent is null)
            {
                return string.Empty;
            }

            var relative = Path.GetRelativePath(owner.FolderPath, parent);
            return relative == "." ? "(top folder)" : relative;
        }
    }

    public string Glyph => FileVisuals.Glyph(Item.Category);
    public SolidColorBrush AccentBrush => FileVisuals.Brush(Item.Category);
    public string SizeText => Item.IsFolder ? string.Empty : Format.Bytes(Item.Bytes);
    public string Reason => Item.Reason;

    public string DateText => Item.Kind == CleanupKind.EmptyFolder
        ? $"Changed {Format.Date(Item.Modified)}"
        : $"Last used {Format.Date(Item.LastUsed)}";

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => owner.NotifySelectionChanged();
}

/// <summary>A filter tile: "Junk files · 1,203 · 2.3 GB". Clicking it shows only that kind.</summary>
public sealed partial class CleanupKindViewModel(CleanupKind? kind, CleanupViewModel owner) : ObservableObject
{
    /// <summary>Null means "everything".</summary>
    public CleanupKind? Kind { get; } = kind;

    public string Title => Kind switch
    {
        null => "Everything",
        CleanupKind.Junk => "Junk files",
        CleanupKind.LargeOld => "Large and old",
        CleanupKind.Unused => "Not used in a long time",
        CleanupKind.EmptyFolder => "Empty folders",
        _ => Kind.ToString()!,
    };

    public string Glyph => Kind switch
    {
        null => "",              // BulletedList
        CleanupKind.Junk => "",  // Broom
        CleanupKind.LargeOld => "", // Package
        CleanupKind.Unused => "",   // Clock
        CleanupKind.EmptyFolder => "", // Folder
        _ => "",
    };

    [ObservableProperty]
    public partial string CountText { get; set; } = "—";

    [ObservableProperty]
    public partial string SizeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => owner.SelectKind(this);
}

/// <summary>A choice in an options combo box ("1 year", "100 MB").</summary>
public sealed record CleanupChoice(string Text, int Value)
{
    public override string ToString() => Text;
}

/// <summary>
/// Cleanup page: finds files not used for a long time, large old files, junk and empty folders under a
/// folder, lets the user review and check them, and moves the checked ones to the Recycle Bin.
/// Nothing is ever deleted without the user's confirmation, and nothing is deleted permanently by this page.
/// </summary>
public sealed partial class CleanupViewModel : ObservableObject
{
    public static IReadOnlyList<CleanupChoice> AgeChoices { get; } =
    [
        new("3 months", 90),
        new("6 months", 180),
        new("1 year", 365),
        new("2 years", 730),
        new("3 years", 1095),
        new("5 years", 1825),
    ];

    public static IReadOnlyList<CleanupChoice> SizeChoices { get; } =
    [
        new("50 MB", 50),
        new("100 MB", 100),
        new("250 MB", 250),
        new("500 MB", 500),
        new("1 GB", 1024),
        new("4 GB", 4096),
    ];

    private readonly ICleanupScanner _scanner;
    private readonly IFileOperationService _operations;
    private readonly INotificationService _notifications;
    private readonly ISettingsService _settings;
    private readonly IAppLogger _log;
    private readonly List<CleanupItemViewModel> _all = [];
    private CancellationTokenSource? _cts;
    private bool _bulkUpdate;
    private bool _initializing = true;

    public CleanupViewModel(string path, ICleanupScanner scanner, IFileOperationService operations, INotificationService notifications, ISettingsService settings, IAppLogger log)
    {
        FolderPath = path;
        _scanner = scanner;
        _operations = operations;
        _notifications = notifications;
        _settings = settings;
        _log = log;

        Kinds =
        [
            new CleanupKindViewModel(null, this) { IsSelected = true },
            new CleanupKindViewModel(CleanupKind.Junk, this),
            new CleanupKindViewModel(CleanupKind.LargeOld, this),
            new CleanupKindViewModel(CleanupKind.Unused, this),
            new CleanupKindViewModel(CleanupKind.EmptyFolder, this),
        ];

        var current = settings.Current;
        AgeIndex = IndexOf(AgeChoices, current.CleanupUnusedDays, fallback: 2);
        SizeIndex = IndexOf(SizeChoices, current.CleanupLargeFileMegabytes, fallback: 1);
        UseLastAccess = current.CleanupUseLastAccess;
        CanUseLastAccess = scanner.LastAccessTracking != LastAccessTracking.Disabled;
        CanRecycle = HasRecycleBin(path);
        _initializing = false;
    }

    public string FolderPath { get; }

    /// <summary>The items shown for the current filter, biggest first (or oldest first).</summary>
    public ObservableCollection<CleanupItemViewModel> Items { get; } = [];

    public ObservableCollection<CleanupKindViewModel> Kinds { get; }

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial bool IsDeleting { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>How "last used" was worked out, and its limits. Always shown, so the dates are not over-trusted.</summary>
    [ObservableProperty]
    public partial string DatesNoteText { get; set; } = string.Empty;

    /// <summary>Warning for system / app folders, removable drives, or a capped list; empty when there is none.</summary>
    [ObservableProperty]
    public partial string WarningText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotalText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int AgeIndex { get; set; }

    [ObservableProperty]
    public partial int SizeIndex { get; set; }

    [ObservableProperty]
    public partial bool UseLastAccess { get; set; }

    [ObservableProperty]
    public partial bool SortOldestFirst { get; set; }

    public bool CanUseLastAccess { get; }

    /// <summary>False on removable and network drives, which have no Recycle Bin: the page is review-only there.</summary>
    public bool CanRecycle { get; }

    public bool HasItems => Items.Count > 0;
    public bool ShowNothingFound => !IsScanning && Items.Count == 0 && StatusText.Length > 0 && _all.Count == 0;
    public bool ShowNothingInFilter => !IsScanning && Items.Count == 0 && _all.Count > 0;
    public bool HasWarning => WarningText.Length > 0;

    public IReadOnlyList<CleanupItemViewModel> CheckedItems => _all.Where(i => i.IsChecked).ToList();
    public bool HasChecked => CanRecycle && !IsDeleting && _all.Any(i => i.IsChecked);

    public string SelectionText
    {
        get
        {
            var checkedItems = _all.Where(i => i.IsChecked).ToList();
            return checkedItems.Count == 0
                ? "Nothing selected"
                : $"{Format.Count(checkedItems.Count, "item")} selected  ·  {Format.Bytes(checkedItems.Sum(i => i.Item.Bytes))}";
        }
    }

    private CleanupKind? SelectedKind => Kinds.FirstOrDefault(k => k.IsSelected)?.Kind;

    // ----- Options ---------------------------------------------------------------------------

    partial void OnAgeIndexChanged(int value) => OptionsChanged();
    partial void OnSizeIndexChanged(int value) => OptionsChanged();
    partial void OnUseLastAccessChanged(bool value) => OptionsChanged();
    partial void OnSortOldestFirstChanged(bool value) => ApplyFilter();

    private void OptionsChanged()
    {
        if (_initializing || AgeIndex < 0 || SizeIndex < 0)
        {
            return;
        }

        _settings.Current.CleanupUnusedDays = AgeChoices[AgeIndex].Value;
        _settings.Current.CleanupLargeFileMegabytes = SizeChoices[SizeIndex].Value;
        _settings.Current.CleanupUseLastAccess = UseLastAccess;
        _settings.Save();
        _ = ScanAsync();
    }

    // ----- Scan --------------------------------------------------------------------------------

    public async Task ScanAsync()
    {
        Cancel();
        var cts = _cts = new CancellationTokenSource();
        _all.Clear();
        Items.Clear();
        foreach (var kind in Kinds)
        {
            kind.CountText = "…";
            kind.SizeText = string.Empty;
        }

        IsScanning = true;
        StatusText = "Looking at files…";
        TotalText = string.Empty;
        WarningText = CanRecycle ? string.Empty : "This drive has no Recycle Bin (removable or network drive), so this page only lists suggestions. Remove items yourself if you are sure.";
        DatesNoteText = DescribeDates(UseLastAccess && CanUseLastAccess);
        NotifyAll();

        var progress = new Progress<CleanupScanProgress>(p =>
        {
            if (!cts.IsCancellationRequested)
            {
                StatusText = $"Looking at files…  {p.FilesScanned:N0} files in {p.FoldersScanned:N0} folders  ·  {Format.Count(p.Found, "suggestion")} so far ({Format.Bytes(p.FoundBytes)})";
            }
        });

        var options = new CleanupOptions(
            AgeChoices[Math.Max(0, AgeIndex)].Value,
            SizeChoices[Math.Max(0, SizeIndex)].Value * 1024L * 1024L,
            UseLastAccess,
            _settings.Current.ShowHiddenItems,
            JunkMinAge: TimeSpan.FromHours(24));

        try
        {
            var report = await _scanner.ScanAsync(FolderPath, options, progress, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            foreach (var item in report.Items)
            {
                _all.Add(new CleanupItemViewModel(item, this));
            }

            UpdateTotals(report.Totals);
            var total = report.Totals.Sum(t => t.Bytes);
            var count = report.Totals.Sum(t => t.Count);
            TotalText = count == 0 ? string.Empty : $"{Format.Bytes(total)} could be freed";
            StatusText = (count == 0 ? "Nothing to clean up" : Format.Count(count, "suggestion"))
                + $"  ·  {report.FilesScanned:N0} files in {report.FoldersScanned:N0} folders checked  ·  {report.Elapsed.TotalSeconds:0.0} s"
                + (report.Inaccessible > 0 ? $"  ·  {Format.Count(report.Inaccessible, "folder")} could not be read" : string.Empty)
                + (report.SkippedFolders > 0 ? $"  ·  {Format.Count(report.SkippedFolders, "system or app folder")} skipped" : string.Empty);
            DatesNoteText = DescribeDates(report.UsedLastAccess);

            var warnings = new List<string>();
            if (!CanRecycle)
            {
                warnings.Add(WarningText);
            }

            if (report.RootIsProtected)
            {
                warnings.Add("This folder belongs to Windows or to installed apps. Old files here can still be needed; check each one before removing it.");
            }

            if (report.RootIsTemp)
            {
                warnings.Add("This is a temp folder: every file older than a day is listed as junk. Files a running app still uses will be skipped by Windows.");
            }

            var capped = report.Totals.Where(t => t.Listed < t.Count).ToList();
            if (capped.Count > 0)
            {
                warnings.Add($"Only the {report.Totals.Max(t => t.Listed):N0} largest items of each kind are listed; totals count all of them. Clean up a smaller folder to see the rest.");
            }

            WarningText = string.Join(Environment.NewLine, warnings.Where(w => w.Length > 0).Distinct());
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn’t scan this folder: {ex.Message}";
            foreach (var kind in Kinds)
            {
                kind.CountText = "—";
            }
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

    private string DescribeDates(bool usedLastAccess) => (_scanner.LastAccessTracking, usedLastAccess) switch
    {
        (LastAccessTracking.Disabled, _) =>
            "Windows isn’t recording when files are opened on this PC, so “last used” is the newer of the modified and created dates. A file you only open and read (a photo, a PDF) can look unused: check before removing.",
        (_, false) =>
            "“Last used” is the newer of the modified and created dates (opened dates are switched off). A file you only open and read can look unused: check before removing.",
        (LastAccessTracking.Unknown, true) =>
            "“Last used” is the newest of the opened, modified and created dates. Windows may not record opened dates on every drive, so a file you only read can still look unused.",
        _ =>
            "“Last used” is the newest of the opened, modified and created dates. Tools that read every file (backup, antivirus) can make old files look recently used.",
    };

    private void UpdateTotals(IReadOnlyList<CleanupKindTotal> totals)
    {
        foreach (var tile in Kinds)
        {
            var matching = tile.Kind is { } kind ? totals.Where(t => t.Kind == kind).ToList() : totals.ToList();
            var count = matching.Sum(t => t.Count);
            var bytes = matching.Sum(t => t.Bytes);
            tile.CountText = count.ToString("N0");
            tile.SizeText = tile.Kind == CleanupKind.EmptyFolder ? string.Empty : Format.Bytes(bytes);
        }
    }

    // ----- Filter and selection ------------------------------------------------------------------

    internal void SelectKind(CleanupKindViewModel tile)
    {
        foreach (var kind in Kinds)
        {
            kind.IsSelected = ReferenceEquals(kind, tile);
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var kind = SelectedKind;
        IEnumerable<CleanupItemViewModel> query = _all.Where(i => kind is null || i.Item.Kind == kind);
        query = SortOldestFirst
            ? query.OrderBy(i => i.Item.LastUsed)
            : query.OrderByDescending(i => i.Item.Bytes).ThenBy(i => i.Item.LastUsed);

        Items.Clear();
        foreach (var item in query)
        {
            Items.Add(item);
        }

        NotifyAll();
    }

    /// <summary>Checks every item in the current filter (not hidden kinds).</summary>
    [RelayCommand]
    private void CheckShown() => SetChecks(Items, true);

    [RelayCommand]
    private void ClearChecks() => SetChecks(_all, false);

    private void SetChecks(IEnumerable<CleanupItemViewModel> items, bool value)
    {
        _bulkUpdate = true;
        foreach (var item in items)
        {
            item.IsChecked = value;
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

    // ----- Removal -----------------------------------------------------------------------------

    /// <summary>
    /// Moves the checked items to the Recycle Bin. Before that, each item is checked again: a file that
    /// changed since the scan, or a "empty" folder that now holds files, is left alone. The caller confirms first.
    /// </summary>
    public async Task RecycleCheckedAsync()
    {
        if (!CanRecycle || IsDeleting)
        {
            return;
        }

        var chosen = CheckedItems;
        var ready = new List<CleanupItemViewModel>();
        var changed = new List<CleanupItemViewModel>();
        foreach (var item in chosen)
        {
            if (StillMatches(item.Item))
            {
                ready.Add(item);
            }
            else
            {
                changed.Add(item);
            }
        }

        // Items that vanished or changed are unchecked so they are not tried again.
        _bulkUpdate = true;
        foreach (var item in changed)
        {
            item.IsChecked = false;
        }

        _bulkUpdate = false;

        if (ready.Count == 0)
        {
            _notifications.Show("Nothing was moved", "The checked items changed or disappeared since the scan. Scan again to refresh the list.", NotificationSeverity.Warning);
            NotifySelectionChanged();
            return;
        }

        IsDeleting = true;
        NotifySelectionChanged();
        try
        {
            var result = await _operations.DeleteAsync(ready.Select(i => i.FullPath).ToList(), useRecycleBin: true);

            // Drop what is really gone (the user may have said No in a Windows prompt).
            var gone = ready.Where(i => i.Item.IsFolder ? !Directory.Exists(i.FullPath) : !File.Exists(i.FullPath)).ToList();
            foreach (var item in gone)
            {
                _all.Remove(item);
                Items.Remove(item);
            }

            var freed = gone.Sum(i => i.Item.Bytes);
            _log.Info($"Cleanup moved {gone.Count} of {ready.Count} items ({freed:N0} bytes) from {FolderPath} to the Recycle Bin");

            if (gone.Count > 0)
            {
                _notifications.Show(
                    $"Moved {Format.Count(gone.Count, "item")} to the Recycle Bin",
                    (freed > 0 ? $"{Format.Bytes(freed)} freed once the Recycle Bin is emptied. " : string.Empty)
                        + "Restore them from the Recycle Bin if you need them back."
                        + (changed.Count > 0 ? $" {Format.Count(changed.Count, "item")} changed since the scan and were left alone." : string.Empty),
                    NotificationSeverity.Success);
            }
            else if (result.Cancelled)
            {
                _notifications.Show("Nothing was moved", "The operation was cancelled.", NotificationSeverity.Informational);
            }

            if (!result.Succeeded && !result.Cancelled)
            {
                _notifications.Show("Some items weren’t moved", result.Error ?? "Unknown error.", NotificationSeverity.Error);
            }

            RecountAfterRemoval();
        }
        finally
        {
            IsDeleting = false;
            NotifyAll();
        }
    }

    /// <summary>True when the item is still what the scan saw: the file is unchanged, the folder still has no files.</summary>
    private static bool StillMatches(CleanupItem item)
    {
        try
        {
            if (item.IsFolder)
            {
                return Directory.Exists(item.FullPath)
                    && !Directory.EnumerateFiles(item.FullPath, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 }).Any();
            }

            var info = new FileInfo(item.FullPath);
            return info.Exists && info.LastWriteTimeUtc == item.Modified.UtcDateTime && info.Length == item.Bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // can't prove it is still safe: leave it
        }
    }

    private void RecountAfterRemoval()
    {
        foreach (var tile in Kinds)
        {
            var matching = _all.Where(i => tile.Kind is null || i.Item.Kind == tile.Kind).ToList();
            tile.CountText = matching.Count.ToString("N0");
            tile.SizeText = tile.Kind == CleanupKind.EmptyFolder ? string.Empty : Format.Bytes(matching.Sum(i => i.Item.Bytes));
        }

        TotalText = _all.Count == 0 ? string.Empty : $"{Format.Bytes(_all.Sum(i => i.Item.Bytes))} could be freed";
        if (_all.Count == 0)
        {
            StatusText = "Nothing left to clean up";
        }
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ShowNothingFound));
        OnPropertyChanged(nameof(ShowNothingInFilter));
        OnPropertyChanged(nameof(HasWarning));
        NotifySelectionChanged();
    }

    partial void OnWarningTextChanged(string value) => OnPropertyChanged(nameof(HasWarning));

    private static int IndexOf(IReadOnlyList<CleanupChoice> choices, int value, int fallback)
    {
        for (var i = 0; i < choices.Count; i++)
        {
            if (choices[i].Value == value)
            {
                return i;
            }
        }

        return fallback;
    }

    private static bool HasRecycleBin(string path)
    {
        try
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || Path.GetPathRoot(path) is not { Length: > 0 } root)
            {
                return false;
            }

            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return false;
        }
    }
}
