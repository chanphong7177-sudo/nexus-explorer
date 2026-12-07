using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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

    public MainWindow(MainViewModel viewModel, IThemeService theme, IShortcutService shortcuts, ISettingsService settings, IAppLogger log)
    {
        ViewModel = viewModel;
        _theme = theme;
        _settings = settings;
        _log = log;
        InitializeComponent();
        ShellFileOperationService.OwnerWindow = WinRT.Interop.WindowNative.GetWindowHandle(this);

        ConfigureTitleBar();
        ConfigureWindow();
        theme.Initialize(this, RootGrid);
        shortcuts.Attach(RootGrid, ViewModel.BuildShortcutCommands());

        AnimationHelper.AttachSlideFade(Sidebar, -16);
        AnimationHelper.AttachSlideFade(Inspector, 16);

        ViewModel.FocusSearchRequested += (_, _) => SearchBox.Focus(FocusState.Keyboard);
        ViewModel.ShortcutsRequested += async (_, _) => await ShowShortcutsAsync();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedTab))
            {
                SyncSearchBox();
            }
        };

        Activated += OnActivated;
        Closed += OnClosed;
        ViewModel.Initialize();
        SyncSearchBox();
    }

    public MainViewModel ViewModel { get; }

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
        ViewModel.SelectedTab?.NavigateToBreadcrumb(args.Index);

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_syncingSearch && args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && ViewModel.SelectedTab is { } tab)
        {
            tab.SearchText = sender.Text;
        }
    }

    private void SyncSearchBox()
    {
        _syncingSearch = true;
        SearchBox.Text = ViewModel.SelectedTab?.SearchText ?? string.Empty;
        _syncingSearch = false;
    }

    private void ViewGrid_Click(object sender, RoutedEventArgs e) => ViewModel.SelectedTab?.ShowGrid();
    private void ViewList_Click(object sender, RoutedEventArgs e) => ViewModel.SelectedTab?.ShowList();
    private void ViewDetails_Click(object sender, RoutedEventArgs e) => ViewModel.SelectedTab?.ShowDetails();

    // ----- Dialogs --------------------------------------------------------------------------

    private async Task ShowShortcutsAsync()
    {
        if (RootGrid.XamlRoot is null || VisualTreeHelperOpenPopups())
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            RequestedTheme = RootGrid.ActualTheme,
            Title = "Keyboard shortcuts",
            Content = new ShortcutsView(ViewModel.Shortcuts.Definitions),
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            _log.Warn("Shortcuts dialog could not be shown.", ex);
        }
    }

    private bool VisualTreeHelperOpenPopups() =>
        Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
            .Any(p => p.Child is ContentDialog);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
