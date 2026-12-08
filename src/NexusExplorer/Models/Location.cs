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
    /// <summary>Recursive search results under <see cref="Location.Path"/>.</summary>
    Search,
    /// <summary>Duplicate file finder for the folder in <see cref="Location.Path"/>.</summary>
    Duplicates,
    /// <summary>Storage analyzer (folder sizes) for the folder in <see cref="Location.Path"/>.</summary>
    Storage,
    /// <summary>Cleanup suggestions (unused, large old, junk, empty folders) for the folder in <see cref="Location.Path"/>.</summary>
    Cleanup,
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
    public const string SearchPrefix = "nexus:search?";
    public const string DuplicatesPrefix = "nexus:duplicates?";
    public const string StoragePrefix = "nexus:storage?";
    public const string CleanupPrefix = "nexus:cleanup?";

    /// <summary>
    /// True for app pages that are not themselves a folder: Home, This PC, Recent, Favorites, and the
    /// tool pages (search, duplicates, storage, cleanup), whose <see cref="Path"/> is the folder they work on.
    /// </summary>
    public bool IsVirtual => Kind is LocationKind.Home or LocationKind.ThisPC or LocationKind.Recent or LocationKind.Favorites
        or LocationKind.Search or LocationKind.Duplicates or LocationKind.Storage or LocationKind.Cleanup;

    /// <summary>Search, duplicates, storage or cleanup page: a tool scoped to the folder in <see cref="Path"/>.</summary>
    public bool IsToolPage => Kind is LocationKind.Search or LocationKind.Duplicates or LocationKind.Storage or LocationKind.Cleanup;

    /// <summary>The search text of a <see cref="LocationKind.Search"/> location, otherwise null.</summary>
    public string? Query { get; init; }

    /// <summary>
    /// Where a <see cref="LocationKind.Search"/> location looks, encoded: "index" for all indexed locations,
    /// otherwise folder paths joined by "|". Null for other kinds.
    /// </summary>
    public string? Scope { get; init; }

    /// <summary>True when the location is a real place on disk that can be pinned or recorded as recent.</summary>
    public bool IsPhysical => !IsVirtual && Path is not null;

    public bool IsSameAs(Location? other) =>
        other is not null && string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase);

    /// <summary>Used by controls (e.g. BreadcrumbBar) that display items via ToString.</summary>
    public override string ToString() => Title;
}
