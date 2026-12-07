namespace NexusExplorer.Models;

public enum SidebarSection
{
    Workspace,
    Libraries,
    Drives,
}

/// <summary>An entry in the left sidebar.</summary>
public sealed class NavigationItem
{
    public required string Title { get; init; }
    public required string Glyph { get; init; }
    public required Location Location { get; init; }
    public required SidebarSection Section { get; init; }
    public string? ToolTip { get; init; }

    /// <summary>Used capacity in percent (drives only).</summary>
    public double? UsagePercent { get; init; }

    /// <summary>Whether the location can be pinned to Favorites.</summary>
    public bool CanPin => Location.IsPhysicalRoot;

    /// <summary>Accessible name used by list containers (screen readers, UI Automation).</summary>
    public override string ToString() => Title;
}
