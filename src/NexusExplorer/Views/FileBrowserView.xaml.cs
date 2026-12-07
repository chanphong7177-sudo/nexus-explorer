using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace NexusExplorer.Views;

/// <summary>
/// Renders the selected tab in Grid, List or Details mode. Bridges selection, double-click,
/// keyboard and context-menu events to <see cref="FileBrowserViewModel"/>.
/// </summary>
public sealed partial class FileBrowserView : UserControl
{
    public static readonly DependencyProperty BrowserProperty = DependencyProperty.Register(
        nameof(Browser), typeof(FileBrowserViewModel), typeof(FileBrowserView), new PropertyMetadata(null, OnBrowserChanged));

    private readonly MainViewModel _main;
    private bool _syncingSelection;
    private FileItemViewModel? _contextItem;

    public FileBrowserView()
    {
        _main = App.Current.Services.GetRequiredService<MainViewModel>();
        InitializeComponent();
    }

    public FileBrowserViewModel? Browser
    {
        get => (FileBrowserViewModel?)GetValue(BrowserProperty);
        set => SetValue(BrowserProperty, value);
    }

    private ListViewBase ActiveList => Browser?.ViewMode switch
    {
        ViewMode.Grid => GridItems,
        ViewMode.List => ListItems,
        _ => DetailsItems,
    };

    private static void OnBrowserChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (FileBrowserView)d;
        if (e.OldValue is FileBrowserViewModel oldBrowser)
        {
            oldBrowser.Navigated -= view.OnNavigated;
            oldBrowser.PropertyChanged -= view.OnBrowserPropertyChanged;
            oldBrowser.ItemsReloaded -= view.OnItemsReloaded;
        }

        if (e.NewValue is FileBrowserViewModel newBrowser)
        {
            newBrowser.Navigated += view.OnNavigated;
            newBrowser.PropertyChanged += view.OnBrowserPropertyChanged;
            newBrowser.ItemsReloaded += view.OnItemsReloaded;
            view.DispatcherQueue.TryEnqueue(view.RestoreSelection);
            AnimationHelper.PlayEntrance(view.RootGrid);
        }
    }

    private void OnNavigated(object? sender, Location location) => AnimationHelper.PlayEntrance(RootGrid);

    // After a refresh (manual or live update) the item objects are new: re-apply the kept selection.
    private void OnItemsReloaded(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(RestoreSelection);

    private void OnBrowserPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileBrowserViewModel.ViewMode))
        {
            DispatcherQueue.TryEnqueue(RestoreSelection);
        }
    }

    /// <summary>Pushes the view model's selection into the active list (after tab or view-mode switches).</summary>
    private void RestoreSelection()
    {
        if (Browser is null)
        {
            return;
        }

        var list = ActiveList;
        _syncingSelection = true;
        try
        {
            if (list.SelectionMode == ListViewSelectionMode.Extended)
            {
                list.SelectedItems.Clear();
                foreach (var item in Browser.SelectedItems.Where(Browser.Items.Contains).ToList())
                {
                    list.SelectedItems.Add(item);
                }
            }
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private void Items_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || Browser is null || !ReferenceEquals(sender, ActiveList))
        {
            return;
        }

        Browser.UpdateSelection(((ListViewBase)sender).SelectedItems.OfType<FileItemViewModel>());
    }

    private void Items_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is FileItemViewModel item)
        {
            Browser?.Open(item);
            e.Handled = true;
        }
    }

    private void Items_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Browser is null)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Enter when Browser.SelectedItems.Count > 0:
                Browser.Open(Browser.SelectedItems[0]);
                e.Handled = true;
                break;
            case VirtualKey.Back:
                Browser.GoBackCommand.Execute(null);
                e.Handled = true;
                break;
            case VirtualKey.Delete:
            case VirtualKey.F2:
                if (Browser.SelectedItems.Count > 0)
                {
                    _main.ShowComingLater(FeatureCatalog.FileOperations);
                }

                e.Handled = true;
                break;
        }
    }

    // ----- Item context menu ---------------------------------------------------------------

    private void ItemFlyout_Opening(object sender, object e)
    {
        var target = (sender as FlyoutBase)?.Target as FrameworkElement;
        _contextItem = target?.DataContext as FileItemViewModel;
        if (_contextItem is null || Browser is null)
        {
            return;
        }

        // Right-clicking an unselected item selects it, like Windows Explorer.
        var list = ActiveList;
        if (!list.SelectedItems.Contains(_contextItem))
        {
            list.SelectedItems.Clear();
            list.SelectedItems.Add(_contextItem);
        }

        var target_ = _contextItem.Model.Target;
        var isContainer = target_ is not null;
        var isFile = _contextItem.Model.Kind == FileItemKind.File;
        OpenMenuItem.IsEnabled = isContainer || isFile;
        OpenInNewTabMenuItem.Visibility = isContainer ? Visibility.Visible : Visibility.Collapsed;

        var canPin = target_?.IsPhysical == true;
        PinMenuItem.Visibility = canPin ? Visibility.Visible : Visibility.Collapsed;
        if (canPin)
        {
            var pinned = _main.IsFavorite(target_!);
            PinMenuItem.Text = pinned ? "Remove from Favorites" : "Add to Favorites";
            PinMenuIcon.Glyph = pinned ? "" : "";
        }

        RemoveRecentMenuItem.Visibility = Browser.CurrentLocation.Kind == LocationKind.Recent ? Visibility.Visible : Visibility.Collapsed;

        // File operations only make sense on real files and folders (Milestone 3).
        var showOperations = _contextItem.Model.Kind is FileItemKind.File or FileItemKind.Folder;
        foreach (var item in new MenuFlyoutItemBase[] { OperationsSeparator, CutMenuItem, CopyMenuItem, RenameMenuItem, DeleteMenuItem })
        {
            item.Visibility = showOperations ? Visibility.Visible : Visibility.Collapsed;
        }

        CopyPathMenuItem.IsEnabled = !_contextItem.IsSample;
        RevealMenuItem.Visibility = showOperations && !_contextItem.IsSample ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Menu_Reveal(object sender, RoutedEventArgs e)
    {
        if (Browser is not null)
        {
            await Browser.RevealInExplorerAsync(_contextItem);
        }
    }

    private void Menu_Open(object sender, RoutedEventArgs e) => Browser?.Open(_contextItem);
    private void Menu_OpenInNewTab(object sender, RoutedEventArgs e) => Browser?.OpenInNewTab(_contextItem);

    private async void Menu_TogglePin(object sender, RoutedEventArgs e)
    {
        if (_contextItem?.Model.Target is { } target)
        {
            await _main.TogglePinAsync(target);
        }
    }

    private async void Menu_RemoveRecent(object sender, RoutedEventArgs e)
    {
        if (_contextItem?.Model.Target is { } target)
        {
            await _main.RemoveFromRecentAsync(target);
        }
    }

    private void Menu_CopyPath(object sender, RoutedEventArgs e)
    {
        if (_contextItem is null || _contextItem.IsSample)
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(_contextItem.FullPath);
        Clipboard.SetContent(package);
    }

    private void Menu_Properties(object sender, RoutedEventArgs e) => _main.IsInspectorOpen = true;

    // ----- Background context menu -----------------------------------------------------------

    private void BackgroundFlyout_Opening(object sender, object e)
    {
        if (Browser is null)
        {
            return;
        }

        BgGridItem.IsChecked = Browser.IsGridView;
        BgListItem.IsChecked = Browser.IsListView;
        BgDetailsItem.IsChecked = Browser.IsDetailsView;
        SortSubMenu.IsEnabled = !Browser.CurrentLocation.IsVirtual;
        SortNameItem.IsChecked = Browser.SortField == SortField.Name;
        SortDateItem.IsChecked = Browser.SortField == SortField.DateModified;
        SortTypeItem.IsChecked = Browser.SortField == SortField.Type;
        SortSizeItem.IsChecked = Browser.SortField == SortField.Size;
        ClearRecentItem.Visibility = Browser.CurrentLocation.Kind == LocationKind.Recent ? Visibility.Visible : Visibility.Collapsed;

        var onDisk = Browser.CurrentLocation.IsPhysical;
        BgHiddenItem.IsChecked = _main.ShowHiddenItems;
        BgHiddenItem.Visibility = onDisk ? Visibility.Visible : Visibility.Collapsed;
        BgRevealItem.Visibility = onDisk ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Bg_ToggleHidden(object sender, RoutedEventArgs e) => _main.ShowHiddenItems = BgHiddenItem.IsChecked;

    private async void Bg_Reveal(object sender, RoutedEventArgs e)
    {
        if (Browser is not null)
        {
            await Browser.RevealInExplorerAsync(null);
        }
    }

    private void Bg_Grid(object sender, RoutedEventArgs e) => Browser?.ShowGrid();
    private void Bg_List(object sender, RoutedEventArgs e) => Browser?.ShowList();
    private void Bg_Details(object sender, RoutedEventArgs e) => Browser?.ShowDetails();
    private void Bg_Refresh(object sender, RoutedEventArgs e) => _main.RefreshAllCommand.Execute(null);
    private async void Bg_ClearRecent(object sender, RoutedEventArgs e) => await _main.ClearRecentAsync();
    private void Bg_SelectAll(object sender, RoutedEventArgs e) => ActiveList.SelectAll();

    private void Sort_Name(object sender, RoutedEventArgs e) => SortFromMenu(SortField.Name);
    private void Sort_Date(object sender, RoutedEventArgs e) => SortFromMenu(SortField.DateModified);
    private void Sort_Type(object sender, RoutedEventArgs e) => SortFromMenu(SortField.Type);
    private void Sort_Size(object sender, RoutedEventArgs e) => SortFromMenu(SortField.Size);

    private void SortFromMenu(SortField field)
    {
        if (Browser is not null && Browser.SortField != field)
        {
            Browser.SortBy(field);
        }
    }

    // ----- Column headers ----------------------------------------------------------------------

    private void Header_Name(object sender, RoutedEventArgs e) => Browser?.SortBy(SortField.Name);
    private void Header_Date(object sender, RoutedEventArgs e) => Browser?.SortBy(SortField.DateModified);
    private void Header_Type(object sender, RoutedEventArgs e) => Browser?.SortBy(SortField.Type);
    private void Header_Size(object sender, RoutedEventArgs e) => Browser?.SortBy(SortField.Size);
}
