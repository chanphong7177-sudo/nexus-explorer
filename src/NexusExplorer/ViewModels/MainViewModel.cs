using System.ComponentModel;
using System.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace NexusExplorer.ViewModels;

/// <summary>
/// Shell state: tabs, layout toggles, theme, notifications. Delegates per-tab work to
/// <see cref="FileBrowserViewModel"/> and owns cross-cutting actions (pinning, new tabs).
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly Func<FileBrowserViewModel> _browserFactory;
    private readonly INavigationService _navigation;
    private readonly IThemeService _theme;
    private readonly ISettingsService _settings;
    private readonly INotificationService _notifications;
    private readonly IMetadataStore _store;
    private readonly IAppLogger _log;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _notificationTimer;
    private readonly Stack<TabItem> _closedTabs = new();

    public MainViewModel(
        Func<FileBrowserViewModel> browserFactory,
        NavigationViewModel sidebar,
        InspectorViewModel inspector,
        HomeViewModel home,
        INavigationService navigation,
        IThemeService theme,
        ISettingsService settings,
        INotificationService notifications,
        IShortcutService shortcuts,
        IMetadataStore store,
        IAppLogger log)
    {
        _browserFactory = browserFactory;
        Sidebar = sidebar;
        Inspector = inspector;
        Home = home;
        Shortcuts = shortcuts;
        _navigation = navigation;
        _theme = theme;
        _settings = settings;
        _notifications = notifications;
        _store = store;
        _log = log;

        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _notificationTimer = _dispatcher.CreateTimer();
        _notificationTimer.Interval = TimeSpan.FromSeconds(5);
        _notificationTimer.IsRepeating = false;
        _notificationTimer.Tick += (_, _) => IsNotificationOpen = false;
        _notifications.NotificationRaised += OnNotificationRaised;
        _theme.ThemeChanged += (_, _) => OnPropertyChanged(nameof(ThemeGlyph));

        IsSidebarOpen = settings.Current.IsSidebarOpen;
        IsInspectorOpen = settings.Current.IsInspectorOpen;
        _showHiddenItems = settings.Current.ShowHiddenItems;
        NotificationTitle = string.Empty;
        NotificationMessage = string.Empty;
    }

    public NavigationViewModel Sidebar { get; }
    public InspectorViewModel Inspector { get; }
    public HomeViewModel Home { get; }
    public IShortcutService Shortcuts { get; }
    public ObservableCollection<FileBrowserViewModel> Tabs { get; } = [];
    public IReadOnlyList<AccentOption> Accents => AccentOption.All;

    /// <summary>Raised when the search box should receive focus.</summary>
    public event EventHandler? FocusSearchRequested;

    /// <summary>Raised when the keyboard shortcut overview should be shown.</summary>
    public event EventHandler? ShortcutsRequested;

    [ObservableProperty]
    public partial FileBrowserViewModel? SelectedTab { get; set; }

    [ObservableProperty]
    public partial bool IsSidebarOpen { get; set; }

    [ObservableProperty]
    public partial bool IsInspectorOpen { get; set; }

    [ObservableProperty] public partial bool IsNotificationOpen { get; set; }
    [ObservableProperty] public partial string NotificationTitle { get; set; }
    [ObservableProperty] public partial string NotificationMessage { get; set; }
    [ObservableProperty] public partial NotificationSeverity NotificationSeverity { get; set; }

    public string ThemeGlyph => _theme.EffectiveTheme == ElementTheme.Dark ? "" : "";
    public string ThemeToolTip => "Toggle light / dark theme (Ctrl+Shift+L)";
    public string VersionText => "NEXUS Explorer 0.1.0  ·  Milestone 1";
    public string DataFolderText => AppPaths.DataDirectory;

    public int ThemeIndex
    {
        get => (int)_theme.Theme;
        set
        {
            if (value >= 0 && value != (int)_theme.Theme)
            {
                _theme.SetTheme((AppTheme)value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(ThemeGlyph));
            }
        }
    }

    public int AccentIndex
    {
        get => Accents.ToList().FindIndex(a => a.Key == _theme.Accent.Key);
        set
        {
            if (value >= 0 && value < Accents.Count && Accents[value].Key != _theme.Accent.Key)
            {
                _theme.SetAccent(Accents[value]);
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Restores the last session (or opens Home) and starts background loads.</summary>
    public void Initialize()
    {
        var restored = false;
        if (_settings.Current.RestoreTabsOnLaunch)
        {
            foreach (var saved in _settings.Current.Tabs)
            {
                if (_navigation.TryResolve(saved.LocationKey) is { } location)
                {
                    AddTab(location, saved.ViewMode, select: false);
                    restored = true;
                }
            }
        }

        if (!restored)
        {
            AddTab(_navigation.Home, null, select: false);
        }

        var index = Math.Clamp(_settings.Current.SelectedTabIndex, 0, Tabs.Count - 1);
        SelectedTab = Tabs[index];

        _ = LoadDrivesAndRelabelTabsAsync();
        _ = InitializeStoreAsync();
    }

    // Restored tabs resolve before drives are detected, so drive names start as "Drive (C:)".
    // Once the volume labels are known, let every tab refresh its title and breadcrumb.
    private async Task LoadDrivesAndRelabelTabsAsync()
    {
        await Sidebar.LoadDrivesAsync();
        foreach (var tab in Tabs)
        {
            tab.RelabelLocation();
        }
    }

    public void SaveSession()
    {
        _settings.Current.Tabs = Tabs.Select(t => new TabItem(t.CurrentLocation.Key, t.ViewMode)).ToList();
        _settings.Current.SelectedTabIndex = SelectedTab is null ? 0 : Math.Max(0, Tabs.IndexOf(SelectedTab));
        _settings.Current.IsSidebarOpen = IsSidebarOpen;
        _settings.Current.IsInspectorOpen = IsInspectorOpen;
        _settings.Save();
    }

    /// <summary>Command map consumed by <see cref="IShortcutService"/>.</summary>
    public IReadOnlyDictionary<string, ICommand> BuildShortcutCommands() => new Dictionary<string, ICommand>
    {
        ["tab.new"] = NewTabCommand,
        ["tab.close"] = CloseCurrentTabCommand,
        ["tab.reopen"] = ReopenClosedTabCommand,
        ["tab.next"] = NextTabCommand,
        ["tab.previous"] = PreviousTabCommand,
        ["nav.back"] = new RelayCommand(() => Execute(SelectedTab?.GoBackCommand)),
        ["nav.forward"] = new RelayCommand(() => Execute(SelectedTab?.GoForwardCommand)),
        ["nav.up"] = new RelayCommand(() => Execute(SelectedTab?.GoUpCommand)),
        ["nav.refresh"] = RefreshAllCommand,
        ["nav.home"] = new RelayCommand(() => Execute(SelectedTab?.GoHomeCommand)),
        ["search.focus"] = new RelayCommand(() => FocusSearchRequested?.Invoke(this, EventArgs.Empty)),
        ["view.grid"] = new RelayCommand(() => SelectedTab?.ShowGrid()),
        ["view.list"] = new RelayCommand(() => SelectedTab?.ShowList()),
        ["view.details"] = new RelayCommand(() => SelectedTab?.ShowDetails()),
        ["layout.sidebar"] = ToggleSidebarCommand,
        ["layout.inspector"] = ToggleInspectorCommand,
        ["theme.toggle"] = ToggleThemeCommand,
        ["view.hidden"] = ToggleHiddenItemsCommand,
        ["file.newfolder"] = NewFolderCommand,
        ["help.shortcuts"] = ShowShortcutsCommand,
    };

    // ----- Tabs -------------------------------------------------------------------------

    [RelayCommand]
    private void NewTab() => AddTab(_navigation.Home, null, select: true);

    public void OpenInNewTab(Location location) => AddTab(location, SelectedTab?.ViewMode, select: true);

    [RelayCommand]
    private void CloseCurrentTab()
    {
        if (SelectedTab is not null)
        {
            CloseTab(SelectedTab);
        }
    }

    public void CloseTab(FileBrowserViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        _closedTabs.Push(new TabItem(tab.CurrentLocation.Key, tab.ViewMode));
        Detach(tab);

        if (Tabs.Count == 1)
        {
            // Never leave the window without a tab: replace the last one with Home.
            AddTab(_navigation.Home, tab.ViewMode, select: true);
            Tabs.Remove(tab);
            return;
        }

        if (ReferenceEquals(SelectedTab, tab))
        {
            SelectedTab = Tabs[index == Tabs.Count - 1 ? index - 1 : index + 1];
        }

        Tabs.Remove(tab);
    }

    public void CloseOtherTabs(FileBrowserViewModel keep)
    {
        foreach (var tab in Tabs.Where(t => !ReferenceEquals(t, keep)).ToList())
        {
            CloseTab(tab);
        }

        SelectedTab = keep;
    }

    public void DuplicateTab(FileBrowserViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        var copy = CreateTab(tab.CurrentLocation, tab.ViewMode);
        Tabs.Insert(index + 1, copy);
        SelectedTab = copy;
    }

    [RelayCommand]
    private void ReopenClosedTab()
    {
        while (_closedTabs.TryPop(out var closed))
        {
            if (_navigation.TryResolve(closed.LocationKey) is { } location)
            {
                AddTab(location, closed.ViewMode, select: true);
                return;
            }
        }
    }

    [RelayCommand]
    private void NextTab() => MoveSelection(+1);

    [RelayCommand]
    private void PreviousTab() => MoveSelection(-1);

    private void MoveSelection(int delta)
    {
        if (Tabs.Count < 2 || SelectedTab is null)
        {
            return;
        }

        var index = (Tabs.IndexOf(SelectedTab) + delta + Tabs.Count) % Tabs.Count;
        SelectedTab = Tabs[index];
    }

    private void AddTab(Location location, ViewMode? viewMode, bool select)
    {
        var tab = CreateTab(location, viewMode);
        Tabs.Add(tab);
        if (select)
        {
            SelectedTab = tab;
        }
    }

    private FileBrowserViewModel CreateTab(Location location, ViewMode? viewMode)
    {
        var tab = _browserFactory();
        if (viewMode is { } mode)
        {
            tab.ViewMode = mode;
        }

        tab.Navigated += OnTabNavigated;
        tab.OpenInNewTabRequested += OnOpenInNewTabRequested;
        _ = tab.NavigateAsync(location);
        return tab;
    }

    private void Detach(FileBrowserViewModel tab)
    {
        tab.Navigated -= OnTabNavigated;
        tab.OpenInNewTabRequested -= OnOpenInNewTabRequested;
        tab.Dispose();
    }

    partial void OnSelectedTabChanged(FileBrowserViewModel? value)
    {
        Inspector.Attach(value);
        Sidebar.Sync(value?.CurrentLocation);
        if (value?.IsHome == true)
        {
            _ = Home.LoadAsync();
        }
    }

    private void OnOpenInNewTabRequested(object? sender, Location location) => OpenInNewTab(location);

    private void OnTabNavigated(object? sender, Location location)
    {
        if (ReferenceEquals(sender, SelectedTab))
        {
            Sidebar.Sync(location);
        }

        if (location.Kind == LocationKind.Home)
        {
            _ = Home.LoadAsync();
        }

        // Only places on disk are recorded; app pages (Home, This PC, ...) are not.
        if (location.IsPhysical)
        {
            _ = RecordVisitAsync(location);
        }
    }

    // ----- Navigation pass-through -------------------------------------------------------

    public void NavigateSidebar(NavigationItem? item)
    {
        if (item is not null && SelectedTab is not null && !item.Location.IsSameAs(SelectedTab.CurrentLocation))
        {
            _ = SelectedTab.NavigateAsync(item.Location);
        }
    }

    [RelayCommand]
    private async Task RefreshAll()
    {
        await Sidebar.LoadDrivesAsync();
        if (SelectedTab is not null)
        {
            await SelectedTab.RefreshCommand.ExecuteAsync(null);
        }
    }

    // ----- Favorites ----------------------------------------------------------------------

    public bool IsFavorite(Location location) => _store.IsFavorite(location.Key);

    public async Task TogglePinAsync(Location location)
    {
        if (!location.IsPhysical)
        {
            return;
        }

        try
        {
            if (_store.IsFavorite(location.Key))
            {
                await _store.RemoveFavoriteAsync(location.Key);
                _notifications.Show("Removed from Favorites", location.Title, NotificationSeverity.Success);
            }
            else
            {
                await _store.AddFavoriteAsync(location);
                _notifications.Show("Added to Favorites", location.Title, NotificationSeverity.Success);
            }

            await RefreshTabsShowingAsync(LocationKind.Favorites);
        }
        catch (Exception ex)
        {
            _log.Error("Favorite could not be updated.", ex);
            _notifications.Show("Favorites could not be updated", ex.Message, NotificationSeverity.Error);
        }
    }

    public async Task RemoveFromRecentAsync(Location location)
    {
        await _store.RemoveRecentAsync(location.Key);
        await RefreshTabsShowingAsync(LocationKind.Recent);
    }

    public async Task ClearRecentAsync()
    {
        await _store.ClearRecentAsync();
        _notifications.Show("Recent locations cleared", "History stored by NEXUS Explorer was removed.", NotificationSeverity.Success);
        await RefreshTabsShowingAsync(LocationKind.Recent);
    }

    private async Task RefreshTabsShowingAsync(LocationKind kind)
    {
        foreach (var tab in Tabs.Where(t => t.CurrentLocation.Kind == kind).ToList())
        {
            await tab.RefreshCommand.ExecuteAsync(null);
        }
    }

    // ----- Layout / theme ----------------------------------------------------------------

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    [RelayCommand]
    private void ToggleInspector() => IsInspectorOpen = !IsInspectorOpen;

    partial void OnIsSidebarOpenChanged(bool value)
    {
        _settings.Current.IsSidebarOpen = value;
        _settings.Save();
    }

    partial void OnIsInspectorOpenChanged(bool value)
    {
        _settings.Current.IsInspectorOpen = value;
        _settings.Save();
    }

    private bool _showHiddenItems;

    /// <summary>Show hidden and system items in folder listings. Applies to every open tab.</summary>
    public bool ShowHiddenItems
    {
        get => _showHiddenItems;
        set
        {
            if (!SetProperty(ref _showHiddenItems, value))
            {
                return;
            }

            _settings.Current.ShowHiddenItems = value;
            _settings.Save();
            foreach (var tab in Tabs.Where(t => t.CurrentLocation.IsPhysical))
            {
                _ = tab.RefreshCommand.ExecuteAsync(null);
            }
        }
    }

    [RelayCommand]
    private void ToggleHiddenItems() => ShowHiddenItems = !ShowHiddenItems;

    [RelayCommand]
    private Task NewFolder() => SelectedTab?.CreateFolderAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private void ToggleTheme()
    {
        _theme.SetTheme(_theme.EffectiveTheme == ElementTheme.Dark ? AppTheme.Light : AppTheme.Dark);
        OnPropertyChanged(nameof(ThemeIndex));
        OnPropertyChanged(nameof(ThemeGlyph));
    }

    [RelayCommand]
    private void ShowShortcuts() => ShortcutsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void FocusSearch() => FocusSearchRequested?.Invoke(this, EventArgs.Empty);

    public void ShowComingLater(PlannedFeature feature) => _notifications.ShowComingLater(feature);

    // ----- Notifications -----------------------------------------------------------------

    private void OnNotificationRaised(object? sender, AppNotification notification)
    {
        void Show()
        {
            NotificationTitle = notification.Title;
            NotificationMessage = notification.Message;
            NotificationSeverity = notification.Severity;
            IsNotificationOpen = true;
            _notificationTimer.Stop();
            _notificationTimer.Start();
        }

        if (_dispatcher.HasThreadAccess)
        {
            Show();
        }
        else
        {
            _dispatcher.TryEnqueue(Show);
        }
    }

    // ----- Helpers -----------------------------------------------------------------------

    private async Task InitializeStoreAsync()
    {
        try
        {
            await _store.InitializeAsync();
        }
        catch (Exception ex)
        {
            _log.Error("Metadata database could not be opened.", ex);
            _notifications.Show("Favorites and Recent are unavailable", "The local database could not be opened. See the log for details.", NotificationSeverity.Warning);
        }
    }

    private async Task RecordVisitAsync(Location location)
    {
        try
        {
            await _store.RecordVisitAsync(location);
        }
        catch (Exception ex)
        {
            _log.Warn($"Visit to {location.Key} was not recorded.", ex);
        }
    }

    private static void Execute(ICommand? command)
    {
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }
}
