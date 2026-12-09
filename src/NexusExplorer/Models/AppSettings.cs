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

    /// <summary>Width of the details and preview pane, in device-independent pixels.</summary>
    public double InspectorWidth { get; set; } = 340;

    /// <summary>Share of the content area given to the left pane in dual-pane mode (0.2 to 0.8).</summary>
    public double DualPaneSplit { get; set; } = 0.5;

    // Browsing
    /// <summary>Show items marked hidden or system (off by default, like Windows Explorer).</summary>
    public bool ShowHiddenItems { get; set; }

    /// <summary>Show image, video, PDF and album-art thumbnails in grid view.</summary>
    public bool ShowThumbnails { get; set; } = true;

    /// <summary>Start media previews automatically when a video or song is selected.</summary>
    public bool AutoPlayMediaPreview { get; set; }

    // Cleanup page
    /// <summary>Files not used for this many days are suggested for cleanup.</summary>
    public int CleanupUnusedDays { get; set; } = 365;

    /// <summary>Unused files at or above this size (MB) are listed as "Large and old".</summary>
    public int CleanupLargeFileMegabytes { get; set; } = 100;

    /// <summary>Count the "last opened" (NTFS last access) date as use, when Windows records it.</summary>
    public bool CleanupUseLastAccess { get; set; } = true;

    // Updates
    /// <summary>Download new versions from GitHub Releases and install them silently when NEXUS closes.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>When GitHub was last asked for a new version (UTC).</summary>
    public DateTimeOffset? LastUpdateCheck { get; set; }

    // Command Center
    /// <summary>Ids of recently run commands, newest first (Command Center "Recently used").</summary>
    public List<string> RecentCommands { get; set; } = [];

    // Shortcuts
    /// <summary>User changes to keyboard shortcuts: command id to gestures ("Ctrl+Shift+P"). An empty list turns the keys off.</summary>
    public Dictionary<string, List<string>> ShortcutOverrides { get; set; } = [];

    // Search
    /// <summary>The background indexer is paused by the user.</summary>
    public bool SearchIndexPaused { get; set; }

    /// <summary>Remember searches for suggestions (kept on this PC only).</summary>
    public bool KeepSearchHistory { get; set; } = true;

    // Transfers
    /// <summary>Compare every copied file with its original (SHA-256) before it gets its final name.</summary>
    public bool VerifyTransfers { get; set; }

    /// <summary>Copy and move with the Windows copy dialog instead of the Transfer Center.</summary>
    public bool UseWindowsCopyEngine { get; set; }

    /// <summary>Transfers that may run at the same time (others wait in the queue).</summary>
    public int ParallelTransfers { get; set; } = 1;

    // Session
    public bool RestoreTabsOnLaunch { get; set; } = true;
    public List<TabItem> Tabs { get; set; } = [];
    public int SelectedTabIndex { get; set; }

    // Window (device-independent pixels)
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool IsMaximized { get; set; }
}
