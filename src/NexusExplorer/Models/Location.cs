namespace NexusExplorer.Models;

/// <summary>The kind of place a browser tab can show.</summary>
public enum LocationKind
{
    /// <summary>Dashboard page (libraries, drives, favorites, recent).</summary>
    Home,
    /// <summary>Overview of libraries and drives.</summary>
    ThisPC,
    /// <summary>Locations recently visited inside NEXUS Explorer.</summary>
    Recent,
    /// <summary>Locations pinned by the user.</summary>
    Favorites,
    /// <summary>A Windows known folder (Desktop, Documents, ...).</summary>
    KnownFolder,
    /// <summary>The root of a drive.</summary>
    Drive,
    /// <summary>Any other folder path.</summary>
    Folder,
}

/// <summary>
/// Immutable description of a navigable place. <see cref="Key"/> is the identity:
/// virtual pages use a <c>nexus:</c> key, file system places use their full path.
/// </summary>
public sealed record Location(string Key, LocationKind Kind, string Title, string Glyph, string? Path = null)
{
    public const string HomeKey = "nexus:home";
    public const string ThisPCKey = "nexus:thispc";
    public const string RecentKey = "nexus:recent";
    public const string FavoritesKey = "nexus:favorites";

    /// <summary>True for app pages that do not map to a file system path.</summary>
    public bool IsVirtual => Kind is LocationKind.Home or LocationKind.ThisPC or LocationKind.Recent or LocationKind.Favorites;

    /// <summary>True when the location is a real place on disk that can be pinned or recorded as recent.</summary>
    public bool IsPhysicalRoot => Kind is LocationKind.KnownFolder or LocationKind.Drive;

    public bool IsSameAs(Location? other) =>
        other is not null && string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase);

    /// <summary>Used by controls (e.g. BreadcrumbBar) that display items via ToString.</summary>
    public override string ToString() => Title;
}
