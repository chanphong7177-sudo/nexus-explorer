using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using NexusExplorer.Views;
using Windows.Graphics;

namespace NexusExplorer;

/// <summary>
/// Shell window: custom title bar with tabs, toolbar, three-pane body and status bar.
/// Code-behind only bridges WinUI events the view model cannot bind to directly.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly IThemeService _theme;
    private readonly ISettingsService _settings;
    private readonly IAppLogger _log;
    private FileBrowserViewModel? _contextTab;
    private bool _syncingSearch;
    private IReadOnlyList<SearchHistoryEntry> _recentSearches = [];

    public MainWindow(MainViewModel viewModel, IThemeService theme, IShortcutService shortcuts, ISettingsService settings, IAppLogger log)
    {
        ViewModel = viewModel;
        TransferCenter = App.Current.Services.GetRequiredService<TransferCenterViewModel>();
        _theme = theme;
        _settings = settings;
        _log = log;
        InitializeComponent();
        ShellFileOperationService.OwnerWindow = WinRT.Interop.WindowNative.GetWindowHandle(this);

        ConfigureTitleBar();
        ConfigureWindow();
        theme.Initialize(this, RootGrid);
        shortcuts.Attach(RootGrid, ViewModel.Commands);

        AnimationHelper.AttachSlideFade(Sidebar, -16);
        AnimationHelper.AttachSlideFade(Inspector, 16);

        // Command Center: one registry for the sheet and the shortcuts; window shortcuts pause while it is open.
        Palette.Initialize(new CommandPaletteViewModel(ViewModel.Commands, shortcuts));
        Palette.CommandInvoked += async (_, id) => await ViewModel.Commands.ExecuteAsync(id);
        Palette.Closed += (_, _) => shortcuts.IsSuspended = false;
        ViewModel.CommandPaletteRequested += (_, _) =>
        {
            if (Palette.IsOpen)
            {
                Palette.Close();
                return;
            }

            shortcuts.IsSuspended = true;
            Palette.Open();
        };
        ViewModel.SettingsRequested += (_, _) => SettingsButton.Flyout?.ShowAt(SettingsButton);

        ViewModel.FocusSearchRequested += (_, _) =>
        {
            SearchBox.Focus(FocusState.Keyboard);
            if (FindDescendant<TextBox>(SearchBox) is { } box)
            {
                box.SelectAll();
            }
        };
        ViewModel.ShortcutsRequested += async (_, _) => await ShowShortcutsAsync();
        ViewModel.SearchIndexSettingsRequested += async (_, _) => await ShowSearchIndexSettingsAsync();
        ViewModel.SaveSearchRequested += async (_, _) => await SaveActiveSearchAsync();
        ViewModel.TransferCenterRequested += (_, _) => ShowTransferCenter();
        ViewModel.HistoryRequested += (_, _) => HistoryButton.Flyout?.ShowAt(HistoryButton);
        ViewModel.UndoRequested += async (_, _) => await App.Current.Services.GetRequiredService<HistoryViewModel>().UndoLatestAsync();
        TransferCenter.OpenRequested += (_, _) => ShowTransferCenter();
        TransferCenter.ConflictsPending += async (_, _) => await AnswerConflictsAsync();
        ViewModel.ActivePaneChanged += (_, _) =>
        {
            SyncSearchBox();
            UpdatePaneChrome();
        };
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.IsDualPane) or nameof(MainViewModel.SecondaryPane))
            {
                UpdatePaneChrome();
            }
        };
        ViewModel.FocusPaneRequested += (_, pane) =>
            (ReferenceEquals(pane, ViewModel.SecondaryPane) ? SecondaryBrowser : Browser).FocusItems();

        Inspector.Width = Math.Clamp(_settings.Current.InspectorWidth, MinInspectorWidth, MaxInspectorWidth);
        InspectorSplitter.ManipulationDelta += InspectorSplitter_ManipulationDelta;
        InspectorSplitter.ManipulationCompleted += (_, _) => _settings.Save();
        PaneSplitter.ManipulationDelta += PaneSplitter_ManipulationDelta;
        PaneSplitter.ManipulationCompleted += (_, _) => _settings.Save();
        SetResizeCursor(InspectorSplitter);
        SetResizeCursor(PaneSplitter);

        Activated += OnActivated;
        Closed += OnClosed;
        ViewModel.Initialize();
        SyncSearchBox();
        UpdatePaneChrome();
    }

    public MainViewModel ViewModel { get; }

    public TransferCenterViewModel TransferCenter { get; }

    private bool _answeringConflicts;

    private void ShowTransferCenter() => TransfersButton.Flyout?.ShowAt(TransfersButton);

    private void TransferSummary_Click(object sender, RoutedEventArgs e) => ShowTransferCenter();

    /// <summary>Shows waiting conflicts one at a time. Only one dialog can be open, so this waits its turn.</summary>
    private async Task AnswerConflictsAsync()
    {
        if (_answeringConflicts)
        {
            return;
        }

        _answeringConflicts = true;
        try
        {
            while (TransferCenter.HasPendingConflicts)
            {
                if (RootGrid.XamlRoot is null)
                {
                    return;
                }

                if (VisualTreeHelperOpenPopups())
                {
                    await Task.Delay(400); // another dialog is open; ask after it closes
                    continue;
                }

                if (TransferCenter.TakeConflict() is not { } request)
                {
                    continue;
                }

                ConflictResolution answer;
                try
                {
                    answer = await TransferConflictDialog.ShowAsync(RootGrid.XamlRoot, RootGrid.ActualTheme, request);
                }
                catch (Exception ex)
                {
                    // Never guess for the user: without an answer the item is skipped, not replaced.
                    _log.Warn("Conflict dialog could not be shown; the item is skipped.", ex);
                    answer = new ConflictResolution(ConflictChoice.Skip);
                }

                request.Answer(answer);
            }
        }
        finally
        {
            _answeringConflicts = false;
        }
    }

    // ----- Window chrome --------------------------------------------------------------------

    private void ConfigureTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.Title = "NEXUS Explorer";

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "NexusExplorer.ico");
        if (File.Exists(icon))
        {
            AppWindow.SetIcon(icon);
        }

        RootGrid.Loaded += (_, _) => UpdateCaptionInset();
        RootGrid.SizeChanged += (_, _) => UpdateCaptionInset();
    }

    private void UpdateCaptionInset()
    {
        var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
        var inset = AppWindow.TitleBar.RightInset / scale;
        if (inset > 0)
        {
            CaptionInsetColumn.Width = new GridLength(inset);
        }
    }

    private void ConfigureWindow()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 960;
            presenter.PreferredMinimumHeight = 600;
        }

        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var width = _settings.Current.WindowWidth ?? 1440;
        var height = _settings.Current.WindowHeight ?? 900;
        var size = new SizeInt32((int)(width * scale), (int)(height * scale));

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        size.Width = Math.Min(size.Width, area.Width);
        size.Height = Math.Min(size.Height, area.Height);
        AppWindow.MoveAndResize(new RectInt32(
            area.X + ((area.Width - size.Width) / 2),
            area.Y + ((area.Height - size.Height) / 2),
            size.Width,
            size.Height));

        if (_settings.Current.IsMaximized && AppWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.Maximize();
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        BrandText.Opacity = args.WindowActivationState == WindowActivationState.Deactivated ? 0.5 : 1.0;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        try
        {
            var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
            var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            _settings.Current.IsMaximized = maximized;
            if (!maximized)
            {
                _settings.Current.WindowWidth = AppWindow.Size.Width / scale;
                _settings.Current.WindowHeight = AppWindow.Size.Height / scale;
            }

            ViewModel.SaveSession();
        }
        catch (Exception ex)
        {
            _log.Warn("Session could not be saved on close.", ex);
        }

        // Last: if a new version was downloaded, start its installer. It waits for this process to exit.
        ViewModel.OnAppClosing();
    }

    // ----- Tabs -----------------------------------------------------------------------------

    private void TabStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TabStrip.SelectedItem is FileBrowserViewModel tab && !ReferenceEquals(tab, ViewModel.SelectedTab))
        {
            ViewModel.SelectedTab = tab;
        }
    }

    private void TabStrip_AddTabButtonClick(TabView sender, object args) => ViewModel.NewTabCommand.Execute(null);

    private void TabStrip_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Item is FileBrowserViewModel tab)
        {
            ViewModel.CloseTab(tab);
        }
    }

    private void TabContextFlyout_Opening(object sender, object e)
    {
        _contextTab = (sender as FlyoutBase)?.Target is FrameworkElement { Tag: FileBrowserViewModel tab } ? tab : ViewModel.SelectedTab;
        CloseOtherTabsItem.IsEnabled = ViewModel.Tabs.Count > 1;
    }

    private void TabMenu_NewTab(object sender, RoutedEventArgs e) => ViewModel.NewTabCommand.Execute(null);

    private void TabMenu_Duplicate(object sender, RoutedEventArgs e)
    {
        if (_contextTab is not null)
        {
            ViewModel.DuplicateTab(_contextTab);
        }
    }

    private void TabMenu_Close(object sender, RoutedEventArgs e)
    {
        if (_contextTab is not null)
        {
            ViewModel.CloseTab(_contextTab);
        }
    }

    private void TabMenu_CloseOthers(object sender, RoutedEventArgs e)
    {
        if (_contextTab is not null)
        {
            ViewModel.CloseOtherTabs(_contextTab);
        }
    }

    private void TabMenu_Reopen(object sender, RoutedEventArgs e) => ViewModel.ReopenClosedTabCommand.Execute(null);

    // ----- Toolbar --------------------------------------------------------------------------

    private void Breadcrumb_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args) =>
        ViewModel.ActivePane?.NavigateToBreadcrumb(args.Index);

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_syncingSearch && args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && ViewModel.ActivePane is { } tab)
        {
            tab.SearchText = sender.Text;
            UpdateSearchSuggestions();
        }
    }

    private async void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        // Load recent searches when the box is entered, so suggestions never wait on the database while typing.
        try
        {
            _recentSearches = _settings.Current.KeepSearchHistory
                ? await ViewModel.SearchHistory.GetHistoryAsync(40)
                : [];
        }
        catch (Exception ex)
        {
            _log.Warn("Recent searches could not be loaded.", ex);
            _recentSearches = [];
        }

        if (SearchBox.FocusState != FocusState.Unfocused)
        {
            UpdateSearchSuggestions();
        }
    }

    private void UpdateSearchSuggestions()
    {
        var suggestions = SearchSuggestions.Build(SearchBox.Text, _recentSearches, ViewModel.SearchHistory.SavedSnapshot);
        SearchBox.ItemsSource = suggestions;
        SearchBox.IsSuggestionListOpen = suggestions.Count > 0;
    }

    private void SearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        // Highlighting an entry puts its text in the box (via ToString); nothing runs until Enter or a click.
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (ViewModel.ActivePane is not { } pane)
        {
            return;
        }

        switch (args.ChosenSuggestion)
        {
            case SearchSuggestion { Kind: SearchSuggestionKind.Filter } filter:
                // A filter keyword only completes the text; keep typing its value.
                _syncingSearch = true;
                sender.Text = filter.Query;
                _syncingSearch = false;
                pane.SearchText = filter.Query;
                if (FindDescendant<TextBox>(sender) is { } box)
                {
                    box.Select(box.Text.Length, 0);
                }

                return;

            case SearchSuggestion { Scope: { } scope } recent:
                sender.IsSuggestionListOpen = false;
                pane.OpenSearch(recent.Query, scope);
                return;
        }

        if (!string.IsNullOrWhiteSpace(args.QueryText))
        {
            sender.IsSuggestionListOpen = false;
            pane.SearchHere(args.QueryText);
        }
    }

    private void SearchIndexSettings_Click(object sender, RoutedEventArgs e)
    {
        SettingsButton.Flyout?.Hide();
        ViewModel.OpenSearchIndexSettings();
    }

    private async Task ShowSearchIndexSettingsAsync()
    {
        if (RootGrid.XamlRoot is null || VisualTreeHelperOpenPopups())
        {
            return;
        }

        var panel = new SearchIndexPanel(App.Current.Services.GetRequiredService<SearchIndexViewModel>());
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            RequestedTheme = RootGrid.ActualTheme,
            Title = "Search index",
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 640 },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;

        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            _log.Warn("Search index settings could not be shown.", ex);
        }
    }

    private async Task SaveActiveSearchAsync()
    {
        if (RootGrid.XamlRoot is null || ViewModel.ActivePane is not { IsSearchPage: true } pane || VisualTreeHelperOpenPopups())
        {
            return;
        }

        var name = await Dialogs.PromptTextAsync(RootGrid.XamlRoot, "Save search", "Name", pane.CurrentLocation.Query ?? string.Empty, "Save");
        if (name is not null)
        {
            await pane.SaveSearchAsync(name);
        }
    }

    private void SyncSearchBox()
    {
        _syncingSearch = true;
        SearchBox.Text = ViewModel.ActivePane?.SearchText ?? string.Empty;
        _syncingSearch = false;
    }

    private void ViewGrid_Click(object sender, RoutedEventArgs e) => ViewModel.ActivePane?.ShowGrid();
    private void ViewList_Click(object sender, RoutedEventArgs e) => ViewModel.ActivePane?.ShowList();
    private void ViewDetails_Click(object sender, RoutedEventArgs e) => ViewModel.ActivePane?.ShowDetails();

    // ----- Panes and splitters -------------------------------------------------------------

    private const double MinInspectorWidth = 260;
    private const double MaxInspectorWidth = 720;

    /// <summary>Column widths for one or two panes, and the accent outline on the active pane.</summary>
    private void UpdatePaneChrome()
    {
        var dual = ViewModel.IsDualPane;
        var split = Math.Clamp(_settings.Current.DualPaneSplit, 0.2, 0.8);
        PrimaryPaneColumn.Width = new GridLength(dual ? split : 1, GridUnitType.Star);
        PaneSplitterColumn.Width = new GridLength(dual ? 8 : 0);
        SecondaryPaneColumn.Width = dual ? new GridLength(1 - split, GridUnitType.Star) : new GridLength(0);

        var normal = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["NexusBorderBrush"];
        var accent = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["NexusAccentBrush"];
        var secondaryActive = dual && ViewModel.IsSecondaryActive;
        ContentCard.BorderBrush = dual && !secondaryActive ? accent : normal;
        SecondaryCard.BorderBrush = secondaryActive ? accent : normal;
    }

    private void PaneSplitter_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        var total = PaneHost.ActualWidth - 8;
        if (total <= 0)
        {
            return;
        }

        var primary = PrimaryPaneColumn.ActualWidth + e.Delta.Translation.X;
        _settings.Current.DualPaneSplit = Math.Clamp(primary / total, 0.2, 0.8);
        UpdatePaneChrome();
    }

    private void InspectorSplitter_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        // The splitter sits on the inspector's left edge: dragging left makes the pane wider.
        var width = Math.Clamp(Inspector.Width - e.Delta.Translation.X, MinInspectorWidth, MaxInspectorWidth);
        Inspector.Width = width;
        _settings.Current.InspectorWidth = width;
    }

    private static void SetResizeCursor(UIElement element)
    {
        element.PointerEntered += (_, _) => ResizeCursor.Apply(element, true);
        element.PointerExited += (_, _) => ResizeCursor.Apply(element, false);
    }

    // ----- Dialogs --------------------------------------------------------------------------

    private async Task ShowShortcutsAsync()
    {
        if (RootGrid.XamlRoot is null || VisualTreeHelperOpenPopups())
        {
            return;
        }

        // ContentDialog caps its width at 548 px by default, which clipped the key chips.
        // Size the editor from the window instead: up to 900 px, never wider than the window
        // (minus margins). Below ~480 px the list scrolls sideways instead of clipping.
        double contentWidth = Math.Clamp(RootGrid.ActualWidth - 120, 480, 900);
        var view = new ShortcutsView(ViewModel.Shortcuts) { Width = contentWidth };

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            RequestedTheme = RootGrid.ActualTheme,
            Title = "Keyboard shortcuts",
            Content = view,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        // 24 px dialog padding on each side, plus a little slack for the scroll bar.
        dialog.Resources["ContentDialogMaxWidth"] = contentWidth + 64;

        // Window shortcuts pause while the editor is open (it records keys itself).
        ViewModel.Shortcuts.IsSuspended = true;
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            _log.Warn("Shortcuts dialog could not be shown.", ex);
        }
        finally
        {
            ViewModel.Shortcuts.IsSuspended = false;
            ViewModel.Shortcuts.IsCapturing = false;
        }
    }

    private bool VisualTreeHelperOpenPopups() =>
        Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
            .Any(p => p.Child is ContentDialog);

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
