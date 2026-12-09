namespace NexusExplorer.ViewModels;

/// <summary>One preview line of the batch rename dialog.</summary>
public sealed class RenamePreviewRow(RenamePlanItem item)
{
    public RenamePlanItem Item { get; } = item;
    public string OldName => Item.OldName;
    public string NewName => Item.NewName;
    public string? Error => Item.Error;
    public bool HasError => Item.Error is not null;
    public double NewNameOpacity => Item.Changes || HasError ? 1.0 : 0.5;
}

/// <summary>
/// State of the batch rename dialog. Every change of an option rebuilds the preview, so what the
/// user sees is exactly what <see cref="ApplyAsync"/> will do.
/// </summary>
public sealed partial class BatchRenameViewModel : ObservableObject
{
    private readonly IReadOnlyList<string> _paths;
    private readonly IAppLogger _log;
    private readonly IOperationHistory? _history;
    private IReadOnlyList<RenamePlanItem> _plan = [];

    public BatchRenameViewModel(IReadOnlyList<string> paths, IAppLogger log, IOperationHistory? history = null)
    {
        _paths = paths;
        _log = log;
        _history = history;
        Pattern = "{name}";
        Find = string.Empty;
        Replace = string.Empty;
        Start = 1;
        Rebuild();
    }

    public ObservableCollection<RenamePreviewRow> Preview { get; } = [];
    public string HeaderText => $"Rename {Format.Count(_paths.Count, "item")}. Tokens: {{name}}  {{n}} or {{n:000}}  {{date}} or {{date:yyyy-MM-dd}}  {{ext}}  {{parent}}";

    [ObservableProperty] public partial string Pattern { get; set; }
    [ObservableProperty] public partial string Find { get; set; }
    [ObservableProperty] public partial string Replace { get; set; }
    [ObservableProperty] public partial bool UseRegex { get; set; }
    [ObservableProperty] public partial bool MatchCase { get; set; }
    [ObservableProperty] public partial bool IncludeExtension { get; set; }

    /// <summary>0 = unchanged, 1 = lower, 2 = upper, 3 = title case (ComboBox index).</summary>
    [ObservableProperty] public partial int CaseIndex { get; set; }

    [ObservableProperty] public partial double Start { get; set; }

    [ObservableProperty] public partial string SummaryText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CanApply { get; set; }

    partial void OnPatternChanged(string value) => Rebuild();
    partial void OnFindChanged(string value) => Rebuild();
    partial void OnReplaceChanged(string value) => Rebuild();
    partial void OnUseRegexChanged(bool value) => Rebuild();
    partial void OnMatchCaseChanged(bool value) => Rebuild();
    partial void OnIncludeExtensionChanged(bool value) => Rebuild();
    partial void OnCaseIndexChanged(int value) => Rebuild();
    partial void OnStartChanged(double value) => Rebuild();

    private void Rebuild()
    {
        // Called from property setters during construction, before the collection is ready.
        if (_paths is null || Preview is null)
        {
            return;
        }

        var options = new BatchRenameOptions
        {
            Pattern = Pattern ?? "{name}",
            Find = Find ?? string.Empty,
            Replace = Replace ?? string.Empty,
            UseRegex = UseRegex,
            MatchCase = MatchCase,
            IncludeExtension = IncludeExtension,
            Case = (NameCase)Math.Clamp(CaseIndex, 0, 3),
            Start = double.IsNaN(Start) ? 1 : (int)Start,
        };

        _plan = BatchRenamer.Plan(_paths, options);
        Preview.Clear();
        foreach (var item in _plan)
        {
            Preview.Add(new RenamePreviewRow(item));
        }

        var errors = _plan.Count(p => p.Error is not null);
        var changes = _plan.Count(p => p.Changes);
        SummaryText = errors > 0
            ? $"{Format.Count(errors, "name")} can’t be used; fix them to continue."
            : changes == 0 ? "No names change yet." : $"{Format.Count(changes, "item")} will be renamed.";
        CanApply = errors == 0 && changes > 0;
    }

    public async Task<BatchRenameResult> ApplyAsync()
    {
        var started = DateTimeOffset.Now;
        var plan = _plan;
        var result = await BatchRenamer.ApplyAsync(plan, _log);
        if (result.Error is null && result.Renamed > 0 && _history is not null)
        {
            var items = plan.Where(p => p.Changes)
                .Select(p => new OperationItem(p.Path, Path.Combine(Path.GetDirectoryName(p.Path)!, p.NewName)))
                .ToList();
            _history.Record(new OperationRecord
            {
                Kind = OperationKind.BatchRename,
                Title = $"Rename {Format.Count(items.Count, "item")} (batch)",
                Started = started,
                Created = DateTimeOffset.Now,
                Items = items,
            });
        }

        return result;
    }

    /// <summary>New paths of the renamed items, to select them after the folder reloads.</summary>
    public IEnumerable<string> NewPaths => _plan.Select(p => Path.Combine(Path.GetDirectoryName(p.Path)!, p.NewName));
}
