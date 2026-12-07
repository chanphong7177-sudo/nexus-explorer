using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace NexusExplorer.Views;

/// <summary>Left navigation: Workspace, Libraries and detected Drives with selection state and context menu.</summary>
public sealed partial class SidebarView : UserControl
{
    private readonly MainViewModel _main;
    private NavigationItem? _contextItem;

    public SidebarView()
    {
        ViewModel = App.Current.Services.GetRequiredService<NavigationViewModel>();
        _main = App.Current.Services.GetRequiredService<MainViewModel>();
        InitializeComponent();
        GroupsSource.Source = ViewModel.Groups;
    }

    public NavigationViewModel ViewModel { get; }

    private void SidebarList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is NavigationItem item)
        {
            _main.NavigateSidebar(item);
        }
    }

    private void ItemFlyout_Opening(object sender, object e)
    {
        _contextItem = ((sender as FlyoutBase)?.Target as FrameworkElement)?.Tag as NavigationItem;
        var canPin = _contextItem?.CanPin == true;
        PinItem.Visibility = canPin ? Visibility.Visible : Visibility.Collapsed;
        PinSeparator.Visibility = canPin || _contextItem?.Section == SidebarSection.Drives ? Visibility.Visible : Visibility.Collapsed;
        RefreshDrivesItem.Visibility = _contextItem?.Section == SidebarSection.Drives ? Visibility.Visible : Visibility.Collapsed;
        if (canPin)
        {
            var pinned = _main.IsFavorite(_contextItem!.Location);
            PinItem.Text = pinned ? "Remove from Favorites" : "Add to Favorites";
            PinIcon.Glyph = pinned ? "" : "";
        }
    }

    private void Menu_Open(object sender, RoutedEventArgs e) => _main.NavigateSidebar(_contextItem);

    private void Menu_OpenInNewTab(object sender, RoutedEventArgs e)
    {
        if (_contextItem is not null)
        {
            _main.OpenInNewTab(_contextItem.Location);
        }
    }

    private async void Menu_TogglePin(object sender, RoutedEventArgs e)
    {
        if (_contextItem is not null)
        {
            await _main.TogglePinAsync(_contextItem.Location);
        }
    }

    private async void Menu_RefreshDrives(object sender, RoutedEventArgs e) => await ViewModel.LoadDrivesAsync();
}
