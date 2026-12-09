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
    private readonly IThumbnailService _thumbnails;
    private readonly ISettingsService _settings;
    private readonly ISearchIndexService _searchIndex;
    private bool _syncingSelection;
    private FileItemViewModel? _contextItem;

    public FileBrowserView()
    {
        _main = App.Current.Services.GetRequiredService<MainViewModel>();
        _thumbnails = App.Current.Services.GetRequiredService<IThumbnailService>();
        _settings = App.Current.Services.GetRequiredService<ISettingsService>();
        _searchIndex = App.Current.Services.GetRequiredService<ISearchIndexService>();
        InitializeComponent();

        // In dual-pane mode, clicking or tabbing into a pane makes it the one the toolbar acts on.
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _main.ActivatePane(Browser)), handledEventsToo: true);
        GotFocus += (_, _) => _main.ActivatePane(Browser);
    }

    public FileBrowserViewModel? Browser
    {
        get => (FileBrowserViewModel?)GetValue(BrowserProperty);
        set => SetValue(BrowserProperty, value);
    }

    /// <summary>Moves keyboard focus into the visible item list (F6 between panes).</summary>
    public void FocusItems()
    {
        if (Browser?.IsBrowsing == true)
        {
            ActiveList.Focus(FocusState.Keyboard);
        }
        else
        {
            Focus(FocusState.Keyboard);
        }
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
            oldBrowser.RenameRequested -= view.OnRenameRequested;
            oldBrowser.DeleteRequested -= view.OnDeleteRequested;
            oldBrowser.BatchRenameRequested -= view.OnBatchRenameRequested;
            oldBrowser.SelectAllRequested -= view.OnSelectAllRequested;
            oldBrowser.FocusItemsRequested -= view.OnFocusItemsRequested;
        }

        if (e.NewValue is FileBrowserViewModel newBrowser)
        {
            newBrowser.Navigated += view.OnNavigated;
            newBrowser.PropertyChanged += view.OnBrowserPropertyChanged;
            newBrowser.ItemsReloaded += view.OnItemsReloaded;
            newBrowser.RenameRequested += view.OnRenameRequested;
            newBrowser.DeleteRequested += view.OnDeleteRequested;
            newBrowser.BatchRenameRequested += view.OnBatchRenameRequested;
            newBrowser.SelectAllRequested += view.OnSelectAllRequested;
            newBrowser.FocusItemsRequested += view.OnFocusItemsRequested;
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

    // Thumbnails load as tiles come into view (virtualized), a few at a time, and stay cached.
    private void GridItems_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue
            || args.Item is not FileItemViewModel item
            || item.ThumbnailRequested
            || !_settings.Current.ShowThumbnails
            || !_thumbnails.HasRichThumbnail(item.Model))
        {
            return;
        }

        item.ThumbnailRequested = true;
        _ = LoadThumbnailAsync(item);
    }

    private async Task LoadThumbnailAsync(FileItemViewModel item)
    {
        // 2x the tile size so thumbnails stay crisp at 200% display scaling.
        item.Thumbnail = await _thumbnails.GetAsync(item.Model, 208);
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
                // Holding Delete auto-repeats; act only on the first press.
                if (!e.KeyStatus.WasKeyDown)
                {
                    _ = DeleteSelectionAsync(permanent: IsDown(VirtualKey.Shift));
                }

                e.Handled = true;
                break;
            case VirtualKey.F2:
                Browser.RequestRename(Browser.SelectedItems.FirstOrDefault());
                e.Handled = true;
                break;
            case VirtualKey.C when IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Shift):
                _ = Browser.CopySelectionAsync(cut: false);
                e.Handled = true;
                break;
            case VirtualKey.X when IsDown(VirtualKey.Control):
                _ = Browser.CopySelectionAsync(cut: true);
                e.Handled = true;
                break;
            case VirtualKey.V when IsDown(VirtualKey.Control):
                _ = Browser.PasteAsync();
                e.Handled = true;
                break;
        }
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ----- File operations ---------------------------------------------------------------

    private bool _deleteInProgress;

    private async Task DeleteSelectionAsync(bool permanent)
    {
        // One delete at a time: a second Delete press while the confirmation (or the shell
        // operation) is still running must not start another one.
        if (_deleteInProgress || Browser is null || XamlRoot is null || Browser.SelectedPaths is not { Count: > 0 } paths)
        {
            return;
        }

        _deleteInProgress = true;
        try
        {
            if (permanent)
            {
                var what = paths.Count == 1 ? $"“{Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0]))}”" : $"these {paths.Count} items";
                var confirmed = await Dialogs.ConfirmAsync(
                    XamlRoot,
                    "Delete permanently?",
                    $"{what} will be deleted permanently. {(paths.Count == 1 ? "It" : "They")} will not go to the Recycle Bin and this can’t be undone.",
                    "Delete permanently");
                (((App)Application.Current).Services.GetService(typeof(NexusExplorer.Services.IAppLogger)) as NexusExplorer.Services.IAppLogger)?.Info($"Permanent delete confirmation: {(confirmed ? "confirmed" : "cancelled")}.");
                if (!confirmed)
                {
                    return;
                }
            }

            await Browser.DeleteSelectionAsync(permanent);
        }
        finally
        {
            _deleteInProgress = false;
        }
    }

    private async void OnRenameRequested(object? sender, FileItemViewModel item)
    {
        if (Browser is null || XamlRoot is null)
        {
            return;
        }

        var browser = Browser;
        var isFolder = item.Model.Kind == FileItemKind.Folder;
        await Dialogs.PromptRenameAsync(
            XamlRoot,
            isFolder ? "Rename folder" : "Rename file",
            item.Name,
            isFolder,
            browser.ValidateName,
            newName => browser.RenameAsync(item, newName));
    }

    // ----- Drag and drop ------------------------------------------------------------------
    // Drags carry real StorageItems (so Explorer, mail clients and other apps accept them) plus a
    // private property with the paths, which lets drops inside NEXUS decide copy vs move synchronously.

    private const string InternalPathsKey = "NexusExplorer.Paths";

    private void Items_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var paths = e.Items.OfType<FileItemViewModel>().Where(FileBrowserViewModel.IsOperable).Select(i => i.Model.FullPath).ToList();
        if (paths.Count == 0)
        {
            e.Cancel = true;
            return;
        }

        e.Data.Properties[InternalPathsKey] = string.Join('\n', paths);
        e.Data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
        e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
        {
            var deferral = request.GetDeferral();
            try
            {
                request.SetData(await FileClipboardService.ToStorageItemsAsync(paths));
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private static IReadOnlyList<string>? InternalPaths(DataPackageView data) =>
        data.Properties.TryGetValue(InternalPathsKey, out var value) && value is string joined
            ? joined.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            : null;

    /// <summary>Explorer's rules: Shift moves, Ctrl copies, otherwise move within a drive and copy across drives.</summary>
    private static DataPackageOperation ChooseOperation(DragEventArgs e, IReadOnlyList<string>? sources, string target)
    {
        if (e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Shift))
        {
            return DataPackageOperation.Move;
        }

        if (e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Control) || sources is null)
        {
            return DataPackageOperation.Copy;
        }

        var targetRoot = Path.GetPathRoot(target);
        return sources.All(s => string.Equals(Path.GetPathRoot(s), targetRoot, StringComparison.OrdinalIgnoreCase))
            ? DataPackageOperation.Move
            : DataPackageOperation.Copy;
    }

    /// <summary>Sets the accepted operation and caption. Returns false when <paramref name="target"/> can't take this drop.</summary>
    private static bool AcceptDrop(DragEventArgs e, string target, string targetName)
    {
        var sources = InternalPaths(e.DataView);
        if (sources is null && !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return false;
        }

        // Dropping a folder onto itself, or items back into the folder they are already in, does nothing.
        if (sources is not null && sources.Any(s => string.Equals(Path.TrimEndingDirectorySeparator(s), Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var operation = ChooseOperation(e, sources, target);
        if (operation == DataPackageOperation.Move && sources is not null
            && sources.All(s => string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)), Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        e.AcceptedOperation = operation;
        e.DragUIOverride.Caption = $"{(operation == DataPackageOperation.Move ? "Move" : "Copy")} to {targetName}";
        e.DragUIOverride.IsCaptionVisible = true;
        return true;
    }

    private async Task DropAsync(DragEventArgs e, string target)
    {
        if (Browser is null)
        {
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var operation = e.AcceptedOperation;
            var sources = InternalPaths(e.DataView);
            if (sources is null && e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                sources = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            }

            if (sources is { Count: > 0 })
            {
                await Browser.TransferAsync(sources, target, operation == DataPackageOperation.Move);
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    // Folder items are drop targets of their own; files fall through to the list (current folder).
    private static FileItemViewModel? DropFolder(object sender) =>
        (sender as FrameworkElement)?.DataContext is FileItemViewModel { Model.Kind: FileItemKind.Folder } item && FileBrowserViewModel.IsOperable(item)
            ? item
            : null;

    private void Item_DragOver(object sender, DragEventArgs e)
    {
        if (DropFolder(sender) is { } folder)
        {
            if (!AcceptDrop(e, folder.Model.FullPath, folder.Name))
            {
                e.AcceptedOperation = DataPackageOperation.None;
            }

            e.Handled = true;
        }
    }

    private async void Item_Drop(object sender, DragEventArgs e)
    {
        if (DropFolder(sender) is { } folder)
        {
            e.Handled = true;
            if (e.AcceptedOperation != DataPackageOperation.None)
            {
                await DropAsync(e, folder.Model.FullPath);
            }
        }
    }

    private void Items_DragOver(object sender, DragEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (Browser is not { CanModifyFolder: true, CurrentLocation.Path: { } folder } || !AcceptDrop(e, folder, Browser.Title))
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private async void Items_Drop(object sender, DragEventArgs e)
    {
        if (e.Handled || Browser is not { CanModifyFolder: true, CurrentLocation.Path: { } folder } || e.AcceptedOperation == DataPackageOperation.None)
        {
            return;
        }

        await DropAsync(e, folder);
    }

    private void Menu_Cut(object sender, RoutedEventArgs e) => _ = Browser?.CopySelectionAsync(cut: true);
    private void Menu_Copy(object sender, RoutedEventArgs e) => _ = Browser?.CopySelectionAsync(cut: false);
    private void Menu_Rename(object sender, RoutedEventArgs e) => Browser?.RequestRename(_contextItem);

    private void Menu_BatchRename(object sender, RoutedEventArgs e) => _ = BatchRenameSelectionAsync();

    // Requests from the Command Center and the shortcut manager reuse the same guarded flows as the menus.
    private void OnDeleteRequested(object? sender, bool permanent) => _ = DeleteSelectionAsync(permanent);

    private void OnBatchRenameRequested(object? sender, EventArgs e) => _ = BatchRenameSelectionAsync();

    private void OnSelectAllRequested(object? sender, EventArgs e)
    {
        if (Browser?.IsItemsPage == true)
        {
            ActiveList.SelectAll();
        }
    }

    private void OnFocusItemsRequested(object? sender, EventArgs e) => FocusItems();

    private async Task BatchRenameSelectionAsync()
    {
        if (Browser is not { } browser || XamlRoot is null || browser.SelectedPathsInViewOrder is not { Count: > 0 } paths)
        {
            return;
        }

        var log = (NexusExplorer.Services.IAppLogger)((App)Application.Current).Services.GetService(typeof(NexusExplorer.Services.IAppLogger))!;
        var model = new BatchRenameViewModel(paths, log, (IOperationHistory?)((App)Application.Current).Services.GetService(typeof(IOperationHistory)));
        if (await BatchRenamePanel.ShowAsync(XamlRoot, model) is { } result)
        {
            await browser.AfterBatchRenameAsync(result, model.NewPaths);
        }
    }

    private void Menu_FindDuplicates(object sender, RoutedEventArgs e) => Browser?.OpenTool(LocationKind.Duplicates, _contextItem);

    private void Menu_AnalyzeStorage(object sender, RoutedEventArgs e) => Browser?.OpenTool(LocationKind.Storage, _contextItem);

    private void Menu_Cleanup(object sender, RoutedEventArgs e) => Browser?.OpenTool(LocationKind.Cleanup, _contextItem);

    private void Menu_OpenLocation(object sender, RoutedEventArgs e)
    {
        if (_contextItem is { } item && Browser is { } browser)
        {
            browser.OpenContainingFolder(item);
        }
    }

    private void Bg_FindDuplicates(object sender, RoutedEventArgs e) => Browser?.OpenTool(LocationKind.Duplicates);

    private void Bg_AnalyzeStorage(object sender, RoutedEventArgs e) => Browser?.OpenTool(LocationKind.Storage);

    private void Bg_Cleanup(object sender, RoutedEventArgs e) => Browser?.OpenTool(LocationKind.Cleanup);
    private void Menu_Delete(object sender, RoutedEventArgs e) => _ = DeleteSelectionAsync(permanent: false);
    private void Menu_DeletePermanently(object sender, RoutedEventArgs e) => _ = DeleteSelectionAsync(permanent: true);
    private void Bg_Paste(object sender, RoutedEventArgs e) => _ = Browser?.PasteAsync();
    private void Bg_NewFolder(object sender, RoutedEventArgs e) => _ = Browser?.CreateFolderAsync();
    private void Bg_NewTextFile(object sender, RoutedEventArgs e) => _ = Browser?.CreateTextFileAsync();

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

        // File operations apply to real files and folders, not to drives or location shortcuts.
        var showOperations = FileBrowserViewModel.IsOperable(_contextItem);
        foreach (var item in new MenuFlyoutItemBase[] { OperationsSeparator, CutMenuItem, CopyMenuItem, RenameMenuItem, DeleteMenuItem, DeletePermanentlyMenuItem })
        {
            item.Visibility = showOperations ? Visibility.Visible : Visibility.Collapsed;
        }

        RenameMenuItem.IsEnabled = Browser.SelectedItems.Count == 1;

        // Dual pane: send the selection to, or open a folder in, the pane next to this one.
        var other = _main.OtherPane(Browser);
        var otherAccepts = other is { CanModifyFolder: true } && !string.Equals(other.CurrentLocation.Path, Browser.CurrentLocation.Path, StringComparison.OrdinalIgnoreCase);
        OpenInOtherPaneMenuItem.Visibility = isContainer ? Visibility.Visible : Visibility.Collapsed;
        OpenInOtherPaneMenuItem.Text = other is null ? "Open in new pane" : "Open in other pane";
        CopyToOtherPaneMenuItem.Visibility = showOperations && otherAccepts ? Visibility.Visible : Visibility.Collapsed;
        MoveToOtherPaneMenuItem.Visibility = showOperations && otherAccepts && Browser.CanModifyFolder ? Visibility.Visible : Visibility.Collapsed;
        if (otherAccepts)
        {
            var name = other!.Title;
            CopyToOtherPaneMenuItem.Text = $"Copy to “{name}”";
            MoveToOtherPaneMenuItem.Text = $"Move to “{name}”";
        }

        // Milestone 5 tools.
        var selectedOperable = Browser.SelectedItems.Count(FileBrowserViewModel.IsOperable);
        BatchRenameMenuItem.Visibility = showOperations ? Visibility.Visible : Visibility.Collapsed;
        BatchRenameMenuItem.Text = selectedOperable > 1 ? $"Batch rename {selectedOperable} items…" : "Batch rename…";
        var folderTool = target_ is { Path: not null } && !_contextItem.IsSample;
        FindDuplicatesMenuItem.Visibility = folderTool ? Visibility.Visible : Visibility.Collapsed;
        AnalyzeStorageMenuItem.Visibility = folderTool ? Visibility.Visible : Visibility.Collapsed;
        CleanupMenuItem.Visibility = folderTool ? Visibility.Visible : Visibility.Collapsed;
        OpenLocationMenuItem.Visibility = _contextItem.Model.ContainingFolder is not null ? Visibility.Visible : Visibility.Collapsed;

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

    private void Menu_OpenInOtherPane(object sender, RoutedEventArgs e)
    {
        if (Browser is not null && _contextItem?.Model.Target is { } target)
        {
            _main.OpenInOtherPane(Browser, target);
        }
    }

    private void Menu_CopyToOtherPane(object sender, RoutedEventArgs e) => _ = SendToOtherPaneAsync(move: false);
    private void Menu_MoveToOtherPane(object sender, RoutedEventArgs e) => _ = SendToOtherPaneAsync(move: true);

    private async Task SendToOtherPaneAsync(bool move)
    {
        if (Browser is null || _main.OtherPane(Browser) is not { CurrentLocation.Path: { } destination } other)
        {
            return;
        }

        var paths = Browser.SelectedPaths;
        if (paths.Count > 0)
        {
            // The destination pane runs the operation so the new items end up selected there.
            await other.TransferAsync(paths, destination, move);
        }
    }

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
        SortSubMenu.IsEnabled = !Browser.CurrentLocation.IsVirtual || Browser.IsSearchPage;
        var hasFolder = Browser.CurrentLocation.Path is not null;
        BgToolsSeparator.Visibility = hasFolder ? Visibility.Visible : Visibility.Collapsed;
        BgFindDuplicatesItem.Visibility = hasFolder ? Visibility.Visible : Visibility.Collapsed;
        BgAnalyzeStorageItem.Visibility = hasFolder ? Visibility.Visible : Visibility.Collapsed;
        BgCleanupItem.Visibility = hasFolder ? Visibility.Visible : Visibility.Collapsed;
        SortNameItem.IsChecked = Browser.SortField == SortField.Name;
        SortDateItem.IsChecked = Browser.SortField == SortField.DateModified;
        SortTypeItem.IsChecked = Browser.SortField == SortField.Type;
        SortSizeItem.IsChecked = Browser.SortField == SortField.Size;
        ClearRecentItem.Visibility = Browser.CurrentLocation.Kind == LocationKind.Recent ? Visibility.Visible : Visibility.Collapsed;

        var onDisk = Browser.CurrentLocation.IsPhysical;
        BgHiddenItem.IsChecked = _main.ShowHiddenItems;
        BgHiddenItem.Visibility = onDisk ? Visibility.Visible : Visibility.Collapsed;
        BgRevealItem.Visibility = onDisk ? Visibility.Visible : Visibility.Collapsed;

        var canModify = Browser.CanModifyFolder;
        foreach (var item in new MenuFlyoutItemBase[] { BgCreateSeparator, BgNewFolderItem, BgNewTextItem, BgPasteItem })
        {
            item.Visibility = onDisk ? Visibility.Visible : Visibility.Collapsed;
        }

        BgNewFolderItem.IsEnabled = canModify;
        BgNewTextItem.IsEnabled = canModify;
        BgPasteItem.IsEnabled = canModify && Browser.ClipboardHasFiles;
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

    // ----- Tool pages (Milestone 5) -------------------------------------------------------

    private async void DeleteDuplicates_Click(object sender, RoutedEventArgs e)
    {
        if (Browser?.Duplicates is not { } duplicates || !duplicates.HasChecked || duplicates.IsDeleting)
        {
            return;
        }

        var files = duplicates.CheckedFiles;
        var confirmed = await Dialogs.ConfirmAsync(
            XamlRoot,
            "Move duplicates to the Recycle Bin?",
            $"{Format.Count(files.Count, "copy", "copies")} ({Format.Bytes(files.Sum(f => f.Group.SizeBytes))}) will go to the Recycle Bin. At least one copy of every file stays where it is.",
            "Move to Recycle Bin");
        if (confirmed)
        {
            await duplicates.DeleteCheckedAsync();
        }
    }

    private void RevealPath_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string path && Browser is { } browser)
        {
            _ = browser.RevealPathAsync(path);
        }
    }

    private async void RecycleCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (Browser?.Cleanup is not { } cleanup || !cleanup.HasChecked || cleanup.IsDeleting)
        {
            return;
        }

        var items = cleanup.CheckedItems;
        var folders = items.Count(i => i.Item.IsFolder);
        var files = items.Count - folders;
        var what = (files, folders) switch
        {
            (> 0, > 0) => $"{Format.Count(files, "file")} and {Format.Count(folders, "empty folder")}",
            (> 0, _) => Format.Count(files, "file"),
            _ => Format.Count(folders, "empty folder"),
        };

        var confirmed = await Dialogs.ConfirmAsync(
            XamlRoot,
            "Move to the Recycle Bin?",
            $"{what} ({Format.Bytes(items.Sum(i => i.Item.Bytes))}) will go to the Recycle Bin. Nothing is deleted permanently: you can restore them from the Recycle Bin. "
                + "Anything that changed since the scan is left alone. If an item is too big for the Recycle Bin, Windows asks before deleting it for good; choose No to keep it.",
            "Move to Recycle Bin");
        if (confirmed)
        {
            await cleanup.RecycleCheckedAsync();
        }
    }

    private void CleanupTemp_Click(object sender, RoutedEventArgs e) => Browser?.OpenTempCleanup();

    private void CleanupDuplicates_Click(object sender, RoutedEventArgs e) => Browser?.OpenTool(LocationKind.Duplicates);

    private void CleanupRescan_Click(object sender, RoutedEventArgs e)
    {
        if (Browser?.Cleanup is { } cleanup)
        {
            _ = cleanup.ScanAsync();
        }
    }

    private void CleanupItems_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is CleanupItemViewModel item)
        {
            Browser?.OpenCleanupItem(item.FullPath);
            e.Handled = true;
        }
    }

    private void StorageRows_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is StorageRowViewModel row)
        {
            Browser?.OpenStorageRow(row);
            e.Handled = true;
        }
    }

    // ----- Search page (0.9.0) ----------------------------------------------------------------------

    /// <summary>Filter chip menu items carry "group|token" in their Tag ("size|size:&gt;1gb"; "size|" clears).</summary>
    private void SearchFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && tag.Split('|', 2) is [var group, var value])
        {
            Browser?.ApplySearchFilter(group, value);
        }
    }

    private void ClearSearchFilters_Click(object sender, RoutedEventArgs e) => Browser?.ClearSearchFilters();

    private void ContentFilterFlyout_Opening(object sender, object e)
    {
        ContentFilterBox.Text = Browser?.SearchContentValue ?? string.Empty;
        ContentFilterBox.SelectAll();
    }

    private void ContentFilterBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ApplyContentFilter(ContentFilterBox.Text);
        }
    }

    private void ContentFilterApply_Click(object sender, RoutedEventArgs e) => ApplyContentFilter(ContentFilterBox.Text);

    private void ContentFilterClear_Click(object sender, RoutedEventArgs e) => ApplyContentFilter(null);

    private void ApplyContentFilter(string? text)
    {
        ContentFilterFlyout.Hide();
        Browser?.ApplySearchFilter("content", text);
    }

    private async void SaveSearch_Click(object sender, RoutedEventArgs e)
    {
        if (Browser is not { IsSearchPage: true } browser || XamlRoot is null)
        {
            return;
        }

        var name = await Dialogs.PromptTextAsync(XamlRoot, "Save search", "Name", browser.CurrentLocation.Query ?? string.Empty, "Save");
        if (name is not null)
        {
            await browser.SaveSearchAsync(name);
        }
    }

    private async void IndexSearchScope_Click(object sender, RoutedEventArgs e)
    {
        if (Browser is { } browser)
        {
            await browser.IndexSearchScopeAsync();
        }
    }

    /// <summary>Builds the scope menu each time it opens: folders searched, drives, indexed locations.</summary>
    private void ScopeFlyout_Opening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || Browser is not { } browser)
        {
            return;
        }

        menu.Items.Clear();
        var scope = browser.CurrentSearchScope;
        var roots = _searchIndex.Roots;

        if (scope.AllIndexed)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = "Every indexed location", IsEnabled = false, Icon = new FontIcon { Glyph = "" } });
        }
        else
        {
            foreach (var folder in scope.Folders)
            {
                var item = new ToggleMenuFlyoutItem { Text = folder, IsChecked = true, IsEnabled = scope.Folders.Count > 1 };
                ToolTipService.SetToolTip(item, scope.Folders.Count > 1 ? "Stop searching this folder" : "The folder being searched");
                item.Click += (_, _) => browser.RemoveSearchFolder(folder);
                menu.Items.Add(item);
            }
        }

        menu.Items.Add(new MenuFlyoutSeparator());

        var addFolder = new MenuFlyoutItem { Text = "Also search a folder…", Icon = new FontIcon { Glyph = "" } };
        addFolder.Click += async (_, _) =>
        {
            if (XamlRoot is { } root && await Dialogs.PickFolderAsync(root) is { } path)
            {
                browser.AddSearchFolder(path);
            }
        };
        menu.Items.Add(addFolder);

        var drives = new MenuFlyoutSubItem { Text = "Search a whole drive", Icon = new FontIcon { Glyph = "" } };
        foreach (var drive in _main.Sidebar.Groups.Where(g => g.Section == SidebarSection.Drives).SelectMany(g => g))
        {
            if (drive.Location.Path is { } driveRoot)
            {
                var item = new MenuFlyoutItem { Text = drive.Title };
                item.Click += (_, _) => browser.SetSearchScope(SearchScope.ForFolder(driveRoot));
                drives.Items.Add(item);
            }
        }

        if (drives.Items.Count > 0)
        {
            menu.Items.Add(drives);
        }

        var everything = new MenuFlyoutItem
        {
            Text = roots.Count > 0 ? "Search every indexed location" : "Search every indexed location (none yet)",
            Icon = new FontIcon { Glyph = "" },
            IsEnabled = roots.Count > 0 && !scope.AllIndexed,
        };
        everything.Click += (_, _) => browser.SetSearchScope(SearchScope.Indexed);
        menu.Items.Add(everything);

        if (roots.Count > 0)
        {
            var indexed = new MenuFlyoutSubItem { Text = "Search one indexed location" };
            foreach (var indexedRoot in roots)
            {
                var item = new MenuFlyoutItem { Text = indexedRoot.Path };
                item.Click += (_, _) => browser.SetSearchScope(SearchScope.ForFolder(indexedRoot.Path));
                indexed.Items.Add(item);
            }

            menu.Items.Add(indexed);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        if (browser.CanIndexSearchScope)
        {
            var index = new MenuFlyoutItem { Text = "Index these folders for instant search" };
            index.Click += async (_, _) => await browser.IndexSearchScopeAsync();
            menu.Items.Add(index);
        }

        var manage = new MenuFlyoutItem { Text = "Manage search index…", Icon = new FontIcon { Glyph = "" } };
        manage.Click += (_, _) => _main.OpenSearchIndexSettings();
        menu.Items.Add(manage);
    }
}
