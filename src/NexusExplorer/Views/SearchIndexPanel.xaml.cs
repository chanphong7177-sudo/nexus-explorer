using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NexusExplorer.Views;

/// <summary>Search index settings, shown in a dialog from Settings or the Command Center.</summary>
public sealed partial class SearchIndexPanel : UserControl
{
    public SearchIndexPanel(SearchIndexViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += async (_, _) => await ViewModel.RefreshAsync();
        Unloaded += (_, _) => ViewModel.Dispose();
    }

    public SearchIndexViewModel ViewModel { get; }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is { } root && await Dialogs.PickFolderAsync(root) is { } path)
        {
            await ViewModel.AddAsync(path, IncludeContentBox.IsChecked == true);
        }
    }

    private void Rescan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: IndexLocationViewModel location })
        {
            ViewModel.RescanNow(location);
        }
    }

    private async void Rebuild_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: IndexLocationViewModel location })
        {
            await ViewModel.RebuildAsync(location);
        }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: IndexLocationViewModel location })
        {
            // Only index entries go away; the folder and its files are not touched.
            await ViewModel.RemoveAsync(location);
        }
    }

    private async void RebuildAll_Click(object sender, RoutedEventArgs e) => await ViewModel.RebuildAsync();

    private async void ClearHistory_Click(object sender, RoutedEventArgs e) => await ViewModel.ClearHistoryAsync();
}
