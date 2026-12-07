namespace NexusExplorer.Models;

/// <summary>User preferences persisted as JSON in %LocalAppData%\NexusExplorer\settings.json.</summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    // Appearance
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    public string AccentKey { get; set; } = AccentOption.Default.Key;

    // Layout
    public bool IsSidebarOpen { get; set; } = true;
    public bool IsInspectorOpen { get; set; } = true;
    public ViewMode DefaultViewMode { get; set; } = ViewMode.Details;

    // Browsing
    /// <summary>Show items marked hidden or system (off by default, like Windows Explorer).</summary>
    public bool ShowHiddenItems { get; set; }

    // Session
    public bool RestoreTabsOnLaunch { get; set; } = true;
    public List<TabItem> Tabs { get; set; } = [];
    public int SelectedTabIndex { get; set; }

    // Window (device-independent pixels)
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool IsMaximized { get; set; }
}
