namespace NexusExplorer.ViewModels;

/// <summary>A titled group of sidebar entries (Workspace, Libraries, Drives).</summary>
public sealed class SidebarGroup(string title, SidebarSection section) : ObservableCollection<NavigationItem>
{
    public string Title { get; } = title;
    public SidebarSection Section { get; } = section;
}

/// <summary>Left sidebar: static workspace / library entries plus dynamically detected drives.</summary>
public sealed partial class NavigationViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    private readonly IFileSystemService _fileSystem;
    private readonly IAppLogger _log;
    private readonly SidebarGroup _drives = new("Drives", SidebarSection.Drives);

    public NavigationViewModel(INavigationService navigation, IFileSystemService fileSystem, IAppLogger log)
    {
        _navigation = navigation;
        _fileSystem = fileSystem;
        _log = log;

        var workspace = new SidebarGroup("Workspace", SidebarSection.Workspace)
        {
            Item(navigation.Home, SidebarSection.Workspace),
            Item(navigation.ThisPC, SidebarSection.Workspace),
            Item(navigation.Recent, SidebarSection.Workspace, "Locations you visited in NEXUS Explorer"),
            Item(navigation.Favorites, SidebarSection.Workspace, "Locations you pinned"),
        };

        var libraries = new SidebarGroup("Libraries", SidebarSection.Libraries);
        foreach (var library in navigation.Libraries)
        {
            libraries.Add(Item(library, SidebarSection.Libraries, library.Path));
        }

        Groups = [workspace, libraries, _drives];
    }

    public ObservableCollection<SidebarGroup> Groups { get; }

    [ObservableProperty]
    public partial NavigationItem? SelectedItem { get; set; }

    [RelayCommand]
    public async Task LoadDrivesAsync()
    {
        try
        {
            var drives = await _fileSystem.GetDrivesAsync();
            var selectedKey = SelectedItem?.Location.Key;
            _drives.Clear();
            foreach (var drive in drives)
            {
                _drives.Add(new NavigationItem
                {
                    Title = drive.DisplayName,
                    Glyph = _navigation.FromDrive(drive).Glyph,
                    Location = _navigation.FromDrive(drive),
                    Section = SidebarSection.Drives,
                    UsagePercent = drive.UsagePercent,
                    ToolTip = drive.IsReady
                        ? $"{drive.DisplayName}\n{Format.Bytes(drive.FreeBytes)} free of {Format.Bytes(drive.TotalBytes)} · {drive.Format}"
                        : $"{drive.DisplayName}\nNot ready",
                });
            }

            if (selectedKey is not null)
            {
                Sync(selectedKey);
            }
        }
        catch (Exception ex)
        {
            _log.Error("Drive detection failed.", ex);
        }
    }

    /// <summary>Highlights the entry matching <paramref name="location"/>, or clears the selection.</summary>
    public void Sync(Location? location) => Sync(location?.Key);

    private void Sync(string? key)
    {
        SelectedItem = key is null
            ? null
            : Groups.SelectMany(g => g).FirstOrDefault(i => string.Equals(i.Location.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    private static NavigationItem Item(Location location, SidebarSection section, string? toolTip = null) => new()
    {
        Title = location.Title,
        Glyph = location.Glyph,
        Location = location,
        Section = section,
        ToolTip = toolTip ?? location.Title,
    };
}
