using System.Diagnostics;
using System.Windows.Input;

namespace NexusExplorer.ViewModels;

/// <summary>
/// Command catalog: every action the Command Center and keyboard shortcuts can run. Each entry
/// calls an existing command or view-model method, so menus, toolbar, shortcuts and the Command
/// Center share one implementation (including the delete confirmations).
/// </summary>
public sealed partial class MainViewModel
{
    private const string NeedFolder = "Open a folder first.";
    private const string NeedSelection = "Select one or more files or folders first.";
    private const string NeedItemsPage = "Not available on this page.";
    private const string NeedWritableFolder = "Open a folder you can change first.";

    /// <summary>Every command of the app, by id. Shared by the Command Center and the shortcut manager.</summary>
    public ICommandRegistry Commands { get; }

    /// <summary>Raised when the Command Center should open (Ctrl+Shift+P).</summary>
    public event EventHandler? CommandPaletteRequested;

    /// <summary>Raised when the settings page should open.</summary>
    public event EventHandler? SettingsRequested;

    [RelayCommand]
    private void OpenCommandPalette() => CommandPaletteRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Gesture text for a command id ("Ctrl+Shift+N"), or empty.</summary>
    public string GestureFor(string commandId) => Shortcuts.GetGestureText(commandId);

    // ----- Context checks (null = available) ----------------------------------------------------

    private string? NeedsPane() => ActivePane is null ? "No tab is open." : null;

    private string? NeedsItemsPage() => ActivePane is { IsItemsPage: true, IsHome: false } ? null : NeedItemsPage;

    private string? NeedsSelection() =>
        NeedsItemsPage() ?? (ActivePane!.OperableSelectionCount == 0 ? NeedSelection : null);

    private string? NeedsSingleSelection() =>
        NeedsSelection() ?? (ActivePane!.OperableSelectionCount != 1 ? "Select exactly one item." : null);

    private string? NeedsWritableFolder() => ActivePane?.CanModifyFolder == true ? null : NeedWritableFolder;

    private string? NeedsFolderScope()
    {
        if (ActivePane is not { } pane)
        {
            return NeedFolder;
        }

        return pane.CurrentLocation.Path is null ? NeedFolder : null;
    }

    private string? NeedsSecondPaneFolder()
    {
        if (!IsDualPane)
        {
            return "Turn on the second pane first (Ctrl+Shift+D).";
        }

        return OtherPane(ActivePane) is { CanModifyFolder: true } ? null : "The other pane must show a folder you can change.";
    }

    // ----- Helpers ---------------------------------------------------------------------------------

    private static async Task RunAsync(ICommand? command)
    {
        switch (command)
        {
            case IAsyncRelayCommand asyncCommand when asyncCommand.CanExecute(null):
                await asyncCommand.ExecuteAsync(null);
                break;
            case not null when command.CanExecute(null):
                command.Execute(null);
                break;
        }
    }

    private Task NavigateActiveAsync(Location location)
    {
        if (ActivePane is { } pane)
        {
            return pane.NavigateAsync(location);
        }

        AddTab(location, null, select: true);
        return Task.CompletedTask;
    }

    private static string OnOff(bool value) => value ? "On" : "Off";

    private AppCommand Cmd(string id, string title, string category, string glyph, Func<Task> execute, string description = "",
        Func<string?>? disabled = null, Func<bool>? visible = null, Func<string?>? state = null, bool destructive = false,
        bool showInPalette = true, params string[] keywords) => new()
        {
            Id = id,
            Title = title,
            Category = category,
            Glyph = glyph,
            Description = description,
            Execute = execute,
            DisabledReason = disabled,
            IsVisible = visible,
            State = state,
            IsDestructive = destructive,
            ShowInPalette = showInPalette,
            Keywords = keywords,
        };

    private static Func<Task> Sync(Action action) => () =>
    {
        action();
        return Task.CompletedTask;
    };

    // ----- Catalog -----------------------------------------------------------------------------------

    private void RegisterCommands()
    {
        var c = Commands;
        const string nav = CommandCategories.Navigation;
        const string files = CommandCategories.Files;
        const string sel = CommandCategories.Selection;
        const string view = CommandCategories.View;
        const string tabs = CommandCategories.Tabs;
        const string search = CommandCategories.Search;
        const string tools = CommandCategories.Tools;
        const string app = CommandCategories.App;

        // Navigation
        c.Register(Cmd("nav.home", "Go to Home", nav, Glyphs.Home, () => RunAsync(ActivePane?.GoHomeCommand),
            "Dashboard with libraries, drives, favorites and recent places.", NeedsPane, keywords: ["dashboard", "start"]));
        c.Register(Cmd("nav.thispc", "Open This PC", nav, Glyphs.ThisPC, () => NavigateActiveAsync(_navigation.ThisPC),
            "Libraries and drives.", keywords: ["computer", "drives"]));
        c.Register(Cmd("nav.recent", "Open Recent locations", nav, Glyphs.Recent, () => NavigateActiveAsync(_navigation.Recent),
            "Folders you visited in NEXUS Explorer.", keywords: ["history", "visited"]));
        c.Register(Cmd("nav.favorites", "Open Favorites", nav, Glyphs.Favorites, () => NavigateActiveAsync(_navigation.Favorites),
            "Locations you pinned.", keywords: ["pinned", "bookmarks", "starred"]));
        foreach (var library in _navigation.Libraries)
        {
            var target = library;
            c.Register(Cmd($"nav.library.{target.Title.ToLowerInvariant()}", $"Open {target.Title}", nav, target.Glyph,
                () => NavigateActiveAsync(target), target.Path ?? string.Empty,
                disabled: () => target.Path is { } p && Directory.Exists(p) ? null : "This library folder was not found.",
                keywords: ["library", "folder"]));
        }

        c.Register(Cmd("nav.back", "Go back", nav, "", () => RunAsync(ActivePane?.GoBackCommand), "Previous location in this tab.",
            () => NeedsPane() ?? (ActivePane!.CanGoBack ? null : "Nothing to go back to."), keywords: ["previous", "history"]));
        c.Register(Cmd("nav.forward", "Go forward", nav, "", () => RunAsync(ActivePane?.GoForwardCommand), "Next location in this tab.",
            () => NeedsPane() ?? (ActivePane!.CanGoForward ? null : "Nothing to go forward to.")));
        c.Register(Cmd("nav.up", "Go up one level", nav, "", () => RunAsync(ActivePane?.GoUpCommand), "Parent folder.",
            () => NeedsPane() ?? (ActivePane!.CanGoUp ? null : "Already at the top."), keywords: ["parent", "folder"]));
        c.Register(Cmd("nav.refresh", "Refresh", nav, "", () => RunAsync(RefreshAllCommand), "Reload the visible folders.",
            keywords: ["reload", "update"]));

        // Drives (detected at run time) and favorites (from the Home dashboard) as dynamic commands.
        c.RegisterProvider(() => Sidebar.Groups
            .Where(g => g.Section == SidebarSection.Drives)
            .SelectMany(g => g)
            .Select(item => Cmd($"nav.drive.{item.Location.Key}", $"Open {item.Title}", nav, item.Glyph,
                () => NavigateActiveAsync(item.Location), item.ToolTip ?? string.Empty, keywords: ["drive", "disk", "volume"])));
        c.RegisterProvider(() => Home.Favorites
            .Where(f => f.Model.Target is not null)
            .Select(f => Cmd($"nav.favorite.{f.Model.Target!.Key}", $"Open {f.Name}", nav, Glyphs.Favorites,
                () => NavigateActiveAsync(f.Model.Target!), f.Model.Target!.Path ?? "Favorite", keywords: ["favorite", "pinned"])));

        // Tabs and windows
        c.Register(Cmd("tab.new", "Open new tab", tabs, "", () => RunAsync(NewTabCommand), "Opens Home in a new tab.", keywords: ["add tab"]));
        c.Register(Cmd("tab.close", "Close current tab", tabs, "", () => RunAsync(CloseCurrentTabCommand), "Closing the last tab opens Home.", NeedsPane));
        c.Register(Cmd("tab.reopen", "Reopen closed tab", tabs, "", () => RunAsync(ReopenClosedTabCommand), "Brings back the tab you closed last.",
            () => _closedTabs.Count > 0 ? null : "No closed tabs to reopen.", keywords: ["restore", "undo close"]));
        c.Register(Cmd("tab.duplicate", "Duplicate tab", tabs, "", Sync(() => { if (SelectedTab is { } t) DuplicateTab(t); }),
            "Opens the same place in a new tab.", () => SelectedTab is null ? "No tab is open." : null, keywords: ["clone", "copy tab"]));
        c.Register(Cmd("tab.closeothers", "Close other tabs", tabs, "", Sync(() => { if (SelectedTab is { } t) CloseOtherTabs(t); }),
            "Keeps only the current tab.", () => Tabs.Count > 1 ? null : "Only one tab is open."));
        c.Register(Cmd("tab.next", "Next tab", tabs, "", () => RunAsync(NextTabCommand), disabled: () => Tabs.Count > 1 ? null : "Only one tab is open."));
        c.Register(Cmd("tab.previous", "Previous tab", tabs, "", () => RunAsync(PreviousTabCommand), disabled: () => Tabs.Count > 1 ? null : "Only one tab is open."));
        c.Register(Cmd("window.new", "Open new window", tabs, "", Sync(OpenNewWindow),
            "A second NEXUS window showing the current folder.", keywords: ["window", "instance"]));

        // View and layout
        c.Register(Cmd("view.grid", "Switch to Grid view", view, "", Sync(() => ActivePane?.ShowGrid()), "Large icons and thumbnails.",
            NeedsItemsPage, state: () => ActivePane?.IsGridView == true ? "Current" : null, keywords: ["icons", "thumbnails", "layout"]));
        c.Register(Cmd("view.list", "Switch to List view", view, "", Sync(() => ActivePane?.ShowList()), "Compact names.",
            NeedsItemsPage, state: () => ActivePane?.IsListView == true ? "Current" : null, keywords: ["layout"]));
        c.Register(Cmd("view.details", "Switch to Details view", view, "", Sync(() => ActivePane?.ShowDetails()), "Name, date, type and size columns.",
            NeedsItemsPage, state: () => ActivePane?.IsDetailsView == true ? "Current" : null, keywords: ["columns", "layout"]));
        c.Register(Cmd("theme.toggle", "Toggle dark mode", view, "", () => RunAsync(ToggleThemeCommand), "Switches between the light and dark theme.",
            state: () => _theme.EffectiveTheme == Microsoft.UI.Xaml.ElementTheme.Dark ? "Dark" : "Light", keywords: ["theme", "light", "night"]));
        c.Register(Cmd("theme.system", "Use the Windows theme", view, "", Sync(() => ThemeIndex = (int)AppTheme.System),
            "Follows the light or dark setting of Windows.", state: () => _theme.Theme == AppTheme.System ? "Current" : null, keywords: ["theme", "auto"]));
        c.Register(Cmd("view.hidden", "Show hidden files", view, "", () => RunAsync(ToggleHiddenItemsCommand),
            "Shows or hides items marked hidden or system.", state: () => OnOff(ShowHiddenItems), keywords: ["hidden", "system", "dot files"]));
        c.Register(Cmd("view.thumbnails", "Show thumbnails", view, "", Sync(() => ShowThumbnails = !ShowThumbnails),
            "Image, video and PDF previews in Grid view.", state: () => OnOff(ShowThumbnails), keywords: ["preview", "images"]));
        c.Register(Cmd("layout.sidebar", "Show sidebar", view, "", () => RunAsync(ToggleSidebarCommand), "Libraries, drives and favorites on the left.",
            state: () => OnOff(IsSidebarOpen), keywords: ["navigation pane"]));
        c.Register(Cmd("layout.inspector", "Show details and preview pane", view, "", () => RunAsync(ToggleInspectorCommand),
            "Preview and properties of the selected item.", state: () => OnOff(IsInspectorOpen), keywords: ["preview", "properties", "inspector"]));
        c.Register(Cmd("layout.dualpane", "Show second pane", view, "", () => RunAsync(ToggleDualPaneCommand),
            "Two folders side by side in this tab.", () => SelectedTab is null ? "No tab is open." : null, state: () => OnOff(IsDualPane),
            keywords: ["dual", "split", "two panes", "commander"]));
        c.Register(Cmd("layout.switchpane", "Switch to the other pane", view, "", Sync(SwitchPane), "Moves the focus between the two panes.",
            visible: () => IsDualPane, keywords: ["focus pane"]));

        foreach (var (field, name, glyph) in new[]
        {
            (SortField.Name, "name", ""),
            (SortField.DateModified, "date modified", ""),
            (SortField.Type, "type", ""),
            (SortField.Size, "size", ""),
        })
        {
            var sortField = field;
            c.Register(Cmd($"sort.{sortField.ToString().ToLowerInvariant()}", $"Sort by {name}", view, glyph,
                Sync(() => { if (ActivePane is { } p && p.SortField != sortField) p.SortBy(sortField); }),
                "Change the sorting mode.", NeedsItemsPage,
                state: () => ActivePane?.SortField == sortField ? (ActivePane.SortDescending ? "Descending" : "Ascending") : null,
                keywords: ["sorting", "order", "arrange"]));
        }

        c.Register(Cmd("sort.reverse", "Reverse sort order", view, "", Sync(() => { if (ActivePane is { } p) p.SortBy(p.SortField); }),
            "Switches between ascending and descending.", NeedsItemsPage,
            state: () => ActivePane is null ? null : ActivePane.SortDescending ? "Descending" : "Ascending",
            keywords: ["sorting mode", "ascending", "descending", "order"]));

        // Files (current folder)
        c.Register(Cmd("file.newfolder", "Create new folder", files, "", () => RunAsync(NewFolderCommand), "Creates a folder here and asks for its name.",
            NeedsWritableFolder, keywords: ["mkdir", "add folder"]));
        c.Register(Cmd("file.newtextfile", "Create new text document", files, "",
            () => ActivePane?.CreateTextFileAsync() ?? Task.CompletedTask, "Creates an empty .txt file here.", NeedsWritableFolder,
            keywords: ["txt", "note", "add file"]));
        c.Register(Cmd("edit.paste", "Paste", files, "", () => ActivePane?.PasteAsync() ?? Task.CompletedTask,
            "Pastes copied or cut files into this folder.",
            () => NeedsWritableFolder() ?? (ActivePane!.ClipboardHasFiles ? null : "The clipboard holds no files."), keywords: ["insert"]));
        c.Register(Cmd("fav.toggle", "Add this folder to Favorites", files, "",
            () => ActivePane?.CurrentLocation is { IsPhysical: true } here ? TogglePinAsync(here) : Task.CompletedTask,
            "Pins or unpins the current folder.",
            () => ActivePane?.CurrentLocation.IsPhysical == true ? null : NeedFolder,
            state: () => ActivePane?.CurrentLocation is { IsPhysical: true } here && IsFavorite(here) ? "Pinned" : null,
            keywords: ["pin", "unpin", "favorite", "bookmark"]));
        c.Register(Cmd("file.revealfolder", "Open this folder in Windows Explorer", files, "",
            () => ActivePane?.RevealInExplorerAsync(null) ?? Task.CompletedTask, "Opens Windows Explorer here.",
            () => ActivePane?.CurrentLocation.IsPhysical == true ? null : NeedFolder, keywords: ["explorer", "shell"]));
        c.Register(Cmd("recent.clear", "Clear recent locations", files, "", ClearRecentAsync,
            "Forgets the folders listed under Recent. Files are not touched.", keywords: ["history", "forget"]));

        // Selection
        c.Register(Cmd("file.open", "Open selected items", sel, "", Sync(() => ActivePane?.OpenSelection()),
            "Folders open here; files open in their apps.", NeedsSelection, keywords: ["launch", "run"]));
        c.Register(Cmd("file.opennewtab", "Open selected folder in new tab", sel, "",
            Sync(() => ActivePane?.OpenInNewTab(ActivePane.SelectedItems.FirstOrDefault(i => i.Model.Target is not null))), string.Empty,
            () => NeedsItemsPage() ?? (ActivePane!.SelectedItems.Any(i => i.Model.Target is not null) ? null : "Select a folder first.")));
        c.Register(Cmd("edit.cut", "Cut", sel, "", () => ActivePane?.CopySelectionAsync(cut: true) ?? Task.CompletedTask,
            "Moves the selection when you paste.", NeedsSelection, keywords: ["move"]));
        c.Register(Cmd("edit.copy", "Copy", sel, "", () => ActivePane?.CopySelectionAsync(cut: false) ?? Task.CompletedTask,
            "Copies the selection when you paste.", NeedsSelection, keywords: ["duplicate"]));
        c.Register(Cmd("edit.selectall", "Select all", sel, "", Sync(() => ActivePane?.RequestSelectAll()), "Selects every item in the list.",
            () => NeedsItemsPage() ?? (ActivePane!.Items.Count > 0 ? null : "The list is empty.")));
        c.Register(Cmd("file.rename", "Rename", sel, "", Sync(() => ActivePane?.RequestRename(ActivePane.SelectedItems.FirstOrDefault(FileBrowserViewModel.IsOperable))),
            "Renames the selected item.", NeedsSingleSelection, keywords: ["name"]));
        c.Register(Cmd("file.batchrename", "Batch rename", sel, "", Sync(() => ActivePane?.RequestBatchRename()),
            "Renames many items with a pattern, with a preview before anything changes.", NeedsSelection, keywords: ["bulk", "multi rename", "numbering"]));
        c.Register(Cmd("file.delete", "Move to Recycle Bin", sel, "", Sync(() => ActivePane?.RequestDelete(permanent: false)),
            "Deletes the selection to the Recycle Bin, where it can be restored.", NeedsSelection,
            destructive: true, keywords: ["delete", "remove", "trash", "recycle"]));
        c.Register(Cmd("file.deletepermanent", "Delete permanently", sel, "", Sync(() => ActivePane?.RequestDelete(permanent: true)),
            "Skips the Recycle Bin. Asks for confirmation first.", NeedsSelection,
            destructive: true, keywords: ["shift delete", "erase", "remove", "purge"]));
        c.Register(Cmd("file.copypath", "Copy path", sel, "", Sync(() => ActivePane?.CopySelectedPathsToClipboard()),
            "Copies the full paths of the selection (or of this folder) as text.",
            () => NeedsPane() ?? (ActivePane!.SelectedItems.Count > 0 || ActivePane.CurrentLocation.IsPhysical ? null : NeedSelection),
            keywords: ["clipboard", "location", "address"]));
        c.Register(Cmd("file.reveal", "Show in Windows Explorer", sel, "",
            () => ActivePane?.RevealInExplorerAsync(ActivePane.SelectedItems.FirstOrDefault()) ?? Task.CompletedTask,
            "Opens Windows Explorer with the item selected.", NeedsSelection, keywords: ["explorer", "reveal"]));
        c.Register(Cmd("file.properties", "Show properties", sel, "", Sync(() => IsInspectorOpen = true),
            "Opens the details and preview pane.", keywords: ["info", "details", "metadata"]));
        c.Register(Cmd("file.copytootherpane", "Copy to the other pane", sel, "",
            () => TransferToOtherPaneAsync(move: false), "Copies the selection into the folder shown in the other pane.",
            () => NeedsSelection() ?? NeedsSecondPaneFolder(), visible: () => IsDualPane, keywords: ["dual pane", "f5"]));
        c.Register(Cmd("file.movetootherpane", "Move to the other pane", sel, "",
            () => TransferToOtherPaneAsync(move: true), "Moves the selection into the folder shown in the other pane.",
            () => NeedsSelection() ?? NeedsSecondPaneFolder(), visible: () => IsDualPane, keywords: ["dual pane", "f6"]));

        // Search
        c.Register(Cmd("search.focus", "Search", search, Glyphs.Search, () => RunAsync(FocusSearchCommand),
            "Type to filter this folder; Enter searches it and every subfolder.", keywords: ["find", "filter", "look for"]));
        RegisterSearchCommands(c);
        RegisterTransferCommands(c);

        // Tools
        c.Register(Cmd("tool.storage", "Open Storage Analyzer", tools, Glyphs.Storage, Sync(() => ActivePane?.OpenTool(LocationKind.Storage)),
            "What takes up space in this folder or drive.", NeedsFolderScope, keywords: ["disk usage", "space", "size", "analyze"]));
        c.Register(Cmd("tool.duplicates", "Find duplicate files", tools, Glyphs.Duplicates, Sync(() => ActivePane?.OpenTool(LocationKind.Duplicates)),
            "Files with identical content in this folder, compared by SHA-256.", NeedsFolderScope, keywords: ["dupes", "same files", "copies"]));
        c.Register(Cmd("tool.cleanup", "Start cleanup scan", tools, Glyphs.Cleanup, Sync(() => ActivePane?.OpenTool(LocationKind.Cleanup)),
            "Unused, large and old files, junk and empty folders. Removal goes to the Recycle Bin.", NeedsFolderScope,
            keywords: ["clean", "free space", "junk", "old files"]));
        c.Register(Cmd("tool.tempcleanup", "Clean temporary files", tools, Glyphs.Cleanup, Sync(() => ActivePane?.OpenTempCleanup()),
            "Opens the cleanup page for your temp folder.", NeedsPane, keywords: ["temp", "cache", "junk"]));

        // App
        c.Register(Cmd("palette.open", "Command Center", app, "", () => RunAsync(OpenCommandPaletteCommand), showInPalette: false));
        c.Register(Cmd("settings.open", "Open Settings", app, "", () => RunAsync(OpenSettingsCommand),
            "Appearance, browsing, search index, transfers, shortcuts and updates.", keywords: ["preferences", "options", "configure"]));
        c.Register(Cmd("help.shortcuts", "Keyboard shortcuts", app, "", () => RunAsync(ShowShortcutsCommand),
            "Every shortcut, and changing them.", keywords: ["keys", "hotkeys", "help"]));
        c.Register(Cmd("app.updates", "Check for updates", app, "", () => RunAsync(CheckForUpdatesCommand),
            "Looks for a newer NEXUS Explorer on GitHub.", () => CanCheckForUpdates ? null : UpdateStatusText,
            visible: () => IsUpdateSupported, keywords: ["update", "version", "upgrade"]));
        c.Register(Cmd("app.datafolder", "Open the NEXUS data folder", app, "",
            () => NavigateActiveAsync(_navigation.FromPath(AppPaths.DataDirectory)), AppPaths.DataDirectory,
            keywords: ["logs", "settings file", "database"]));
    }

    private async Task TransferToOtherPaneAsync(bool move)
    {
        if (ActivePane is not { } source || OtherPane(source) is not { CurrentLocation.Path: { } destination } other)
        {
            return;
        }

        var paths = source.SelectedPaths;
        if (paths.Count > 0)
        {
            await other.TransferAsync(paths, destination, move);
        }
    }

    /// <summary>Starts a second NEXUS window (a separate process) showing the current folder.</summary>
    private void OpenNewWindow()
    {
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("The program path is unknown.");
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add(LaunchOptions.NewWindowSwitch);
            if (ActivePane?.CurrentLocation is { IsPhysical: true, Path: { } folder })
            {
                start.ArgumentList.Add(folder);
            }

            Process.Start(start);
        }
        catch (Exception ex)
        {
            _log.Error("New window could not be started.", ex);
            _notifications.Show("Couldn’t open a new window", ex.Message, NotificationSeverity.Error);
        }
    }
}
