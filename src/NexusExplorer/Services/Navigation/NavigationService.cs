using NexusExplorer.Services.Platform;

namespace NexusExplorer.Services.Navigation;

public interface INavigationService
{
    Location Home { get; }
    Location ThisPC { get; }
    Location Recent { get; }
    Location Favorites { get; }

    /// <summary>Desktop, Documents, Downloads, Pictures, Videos, Music (real paths).</summary>
    IReadOnlyList<Location> Libraries { get; }

    /// <summary>Builds a location for a file system path (drive, known folder or plain folder).</summary>
    Location FromPath(string path);

    Location FromDrive(DriveDescriptor drive);

    /// <summary>Resolves a persisted key (virtual key or path). Returns null if it is not usable.</summary>
    Location? TryResolve(string? key);

    Location? GetParent(Location location);
    IReadOnlyList<Location> GetBreadcrumb(Location location);

    /// <summary>Recursive search for <paramref name="query"/> under <paramref name="folder"/>.</summary>
    Location Search(string folder, string query);

    /// <summary>Search in several folders, or in every indexed location.</summary>
    Location Search(SearchScope scope, string query);

    /// <summary>Duplicate finder page for <paramref name="folder"/>.</summary>
    Location Duplicates(string folder);

    /// <summary>Storage analyzer page for <paramref name="folder"/>.</summary>
    Location Storage(string folder);

    /// <summary>Cleanup page (old, unused and junk files) for <paramref name="folder"/>.</summary>
    Location Cleanup(string folder);

    /// <summary>Returns the library that contains <paramref name="path"/>, if any.</summary>
    (Location Library, KnownFolderId Id)? FindLibraryAncestor(string path);

    /// <summary>Updates the cache used to title drive roots.</summary>
    void RegisterDrives(IEnumerable<DriveDescriptor> drives);
}

/// <summary>
/// Resolves locations, parents and breadcrumbs. Pure path logic: it never touches the disk,
/// so it is safe to call on the UI thread.
/// </summary>
public sealed class NavigationService : INavigationService
{
    private readonly Dictionary<string, DriveDescriptor> _drives = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(Location Location, KnownFolderId Id)> _libraries;

    public NavigationService()
    {
        Home = new Location(Location.HomeKey, LocationKind.Home, "Home", Glyphs.Home);
        ThisPC = new Location(Location.ThisPCKey, LocationKind.ThisPC, "This PC", Glyphs.ThisPC);
        Recent = new Location(Location.RecentKey, LocationKind.Recent, "Recent", Glyphs.Recent);
        Favorites = new Location(Location.FavoritesKey, LocationKind.Favorites, "Favorites", Glyphs.Favorites);

        _libraries =
        [
            (Library(KnownFolderId.Desktop, "Desktop", Glyphs.Desktop), KnownFolderId.Desktop),
            (Library(KnownFolderId.Documents, "Documents", Glyphs.Documents), KnownFolderId.Documents),
            (Library(KnownFolderId.Downloads, "Downloads", Glyphs.Downloads), KnownFolderId.Downloads),
            (Library(KnownFolderId.Pictures, "Pictures", Glyphs.Pictures), KnownFolderId.Pictures),
            (Library(KnownFolderId.Videos, "Videos", Glyphs.Videos), KnownFolderId.Videos),
            (Library(KnownFolderId.Music, "Music", Glyphs.Music), KnownFolderId.Music),
        ];
        Libraries = _libraries.Select(l => l.Location).ToList();
    }

    public Location Home { get; }
    public Location ThisPC { get; }
    public Location Recent { get; }
    public Location Favorites { get; }
    public IReadOnlyList<Location> Libraries { get; }

    public void RegisterDrives(IEnumerable<DriveDescriptor> drives)
    {
        lock (_drives)
        {
            _drives.Clear();
            foreach (var drive in drives)
            {
                _drives[Normalize(drive.RootPath)] = drive;
            }
        }
    }

    public Location FromDrive(DriveDescriptor drive) =>
        new(Normalize(drive.RootPath), LocationKind.Drive, drive.DisplayName, DriveGlyph(drive.DriveType), Normalize(drive.RootPath));

    public Location FromPath(string path)
    {
        var normalized = Normalize(path);

        foreach (var (library, _) in _libraries)
        {
            if (string.Equals(library.Path, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return library;
            }
        }

        if (IsDriveRoot(normalized))
        {
            DriveDescriptor? drive;
            lock (_drives)
            {
                _drives.TryGetValue(normalized, out drive);
            }

            return drive is not null
                ? FromDrive(drive)
                : new Location(normalized, LocationKind.Drive, $"Drive ({normalized.TrimEnd('\\')})", Glyphs.FixedDrive, normalized);
        }

        var name = System.IO.Path.GetFileName(normalized);
        return new Location(normalized, LocationKind.Folder, string.IsNullOrEmpty(name) ? normalized : name, Glyphs.Folder, normalized);
    }

    public Location? TryResolve(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        return key.ToLowerInvariant() switch
        {
            Location.HomeKey => Home,
            Location.ThisPCKey => ThisPC,
            Location.RecentKey => Recent,
            Location.FavoritesKey => Favorites,
            var k when k.StartsWith(Location.SearchPrefix, StringComparison.Ordinal) => ResolveTool(key, LocationKind.Search),
            var k when k.StartsWith(Location.DuplicatesPrefix, StringComparison.Ordinal) => ResolveTool(key, LocationKind.Duplicates),
            var k when k.StartsWith(Location.StoragePrefix, StringComparison.Ordinal) => ResolveTool(key, LocationKind.Storage),
            var k when k.StartsWith(Location.CleanupPrefix, StringComparison.Ordinal) => ResolveTool(key, LocationKind.Cleanup),
            _ when System.IO.Path.IsPathFullyQualified(key) => FromPath(key),
            _ => null,
        };
    }

    // ----- Tool pages -----------------------------------------------------------------------
    // Keys look like "nexus:search?in=<escaped folder>&q=<escaped query>", so a search tab can be
    // restored after a restart and back/forward work like for folders.

    public Location Search(string folder, string query)
    {
        var scope = FromPath(folder);
        var trimmed = query.Trim();
        return new Location(
            $"{Location.SearchPrefix}in={Uri.EscapeDataString(scope.Path!)}&q={Uri.EscapeDataString(trimmed)}",
            LocationKind.Search,
            $"“{trimmed}” in {scope.Title}",
            Glyphs.Search,
            scope.Path)
        {
            Query = trimmed,
            Scope = scope.Path,
        };
    }

    public Location Search(SearchScope scope, string query)
    {
        if (!scope.AllIndexed && scope.Folders.Count == 1)
        {
            return Search(scope.Folders[0], query);
        }

        var trimmed = query.Trim();
        var encoded = scope.Encode();
        return new Location(
            $"{Location.SearchPrefix}scope={Uri.EscapeDataString(encoded)}&q={Uri.EscapeDataString(trimmed)}",
            LocationKind.Search,
            $"“{trimmed}” in {scope.Describe()}",
            Glyphs.Search,
            scope.AllIndexed ? null : scope.Folders.FirstOrDefault())
        {
            Query = trimmed,
            Scope = encoded,
        };
    }

    public Location Duplicates(string folder)
    {
        var scope = FromPath(folder);
        return new Location($"{Location.DuplicatesPrefix}in={Uri.EscapeDataString(scope.Path!)}", LocationKind.Duplicates, $"Duplicates in {scope.Title}", Glyphs.Duplicates, scope.Path);
    }

    public Location Storage(string folder)
    {
        var scope = FromPath(folder);
        return new Location($"{Location.StoragePrefix}in={Uri.EscapeDataString(scope.Path!)}", LocationKind.Storage, $"Storage of {scope.Title}", Glyphs.Storage, scope.Path);
    }

    public Location Cleanup(string folder)
    {
        var scope = FromPath(folder);
        return new Location($"{Location.CleanupPrefix}in={Uri.EscapeDataString(scope.Path!)}", LocationKind.Cleanup, $"Clean up {scope.Title}", Glyphs.Cleanup, scope.Path);
    }

    private Location? ResolveTool(string key, LocationKind kind)
    {
        var query = key[(key.IndexOf('?') + 1)..];
        string? folder = null, text = null, scope = null;
        foreach (var part in query.Split('&'))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var value = Uri.UnescapeDataString(part[(eq + 1)..]);
            switch (part[..eq])
            {
                case "in": folder = value; break;
                case "q": text = value; break;
                case "scope": scope = value; break;
            }
        }

        if (kind == LocationKind.Search && scope is not null && !string.IsNullOrWhiteSpace(text))
        {
            var decoded = SearchScope.Decode(scope);
            return decoded.IsEmpty ? null : Search(decoded, text);
        }

        if (folder is null || !System.IO.Path.IsPathFullyQualified(folder))
        {
            return null;
        }

        return kind switch
        {
            LocationKind.Search when !string.IsNullOrWhiteSpace(text) => Search(folder, text),
            LocationKind.Duplicates => Duplicates(folder),
            LocationKind.Storage => Storage(folder),
            LocationKind.Cleanup => Cleanup(folder),
            _ => null,
        };
    }

    public Location? GetParent(Location location)
    {
        if (location.IsToolPage && location.Path is not null)
        {
            return FromPath(location.Path); // "Up" from a tool page returns to its folder
        }

        switch (location.Kind)
        {
            case LocationKind.Home:
                return null;
            case LocationKind.ThisPC:
            case LocationKind.Recent:
            case LocationKind.Favorites:
                return Home;
            case LocationKind.Drive:
                return ThisPC;
        }

        var parent = location.Path is null ? null : System.IO.Path.GetDirectoryName(location.Path);
        return string.IsNullOrEmpty(parent) ? ThisPC : FromPath(parent);
    }

    public IReadOnlyList<Location> GetBreadcrumb(Location location)
    {
        if (location.IsToolPage && location.Path is not null)
        {
            return [.. GetBreadcrumb(FromPath(location.Path)), location];
        }

        if (location.IsVirtual || location.Path is null)
        {
            return location.Kind == LocationKind.Home ? [Home] : [Home, location];
        }

        var chain = new List<Location>();
        Location? current = location;
        while (current is not null && current.Kind != LocationKind.ThisPC)
        {
            chain.Add(current);
            current = GetParent(current);
        }

        chain.Add(ThisPC);
        chain.Reverse();
        return chain;
    }

    public (Location Library, KnownFolderId Id)? FindLibraryAncestor(string path)
    {
        var normalized = Normalize(path);
        foreach (var (library, id) in _libraries)
        {
            var root = library.Path!;
            if (normalized.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return (library, id);
            }
        }

        return null;
    }

    private static Location Library(KnownFolderId id, string title, string glyph)
    {
        var path = Normalize(KnownFolders.GetPath(id));
        return new Location(path, LocationKind.KnownFolder, title, glyph, path);
    }

    private static string Normalize(string path)
    {
        var trimmed = path.Trim().Replace('/', '\\');
        if (trimmed.Length == 2 && trimmed[1] == ':')
        {
            return trimmed.ToUpperInvariant() + "\\";
        }

        if (IsDriveRoot(trimmed))
        {
            return char.ToUpperInvariant(trimmed[0]) + ":\\";
        }

        return trimmed.TrimEnd('\\');
    }

    private static bool IsDriveRoot(string path) => path.Length == 3 && path[1] == ':' && path[2] == '\\';

    private static string DriveGlyph(DriveType type) => type switch
    {
        DriveType.Removable => Glyphs.RemovableDrive,
        DriveType.Network => Glyphs.NetworkDrive,
        DriveType.CDRom => Glyphs.OpticalDrive,
        _ => Glyphs.FixedDrive,
    };
}
