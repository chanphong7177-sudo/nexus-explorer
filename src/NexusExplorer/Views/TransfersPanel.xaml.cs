using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NexusExplorer.Views;

/// <summary>The Transfer Center list (opened from the title bar, the status bar or Ctrl+Shift+J).</summary>
public sealed partial class TransfersPanel : UserControl
{
    public TransfersPanel()
    {
        ViewModel = App.Current.Services.GetRequiredService<TransferCenterViewModel>();
        InitializeComponent();
    }

    public TransferCenterViewModel ViewModel { get; }

    private static TransferItemViewModel? ItemOf(object sender) => (sender as FrameworkElement)?.Tag as TransferItemViewModel;

    private void Pause_Click(object sender, RoutedEventArgs e) => ViewModel.PauseCommand.Execute(ItemOf(sender));

    private void Resume_Click(object sender, RoutedEventArgs e) => ViewModel.ResumeCommand.Execute(ItemOf(sender));

    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.CancelCommand.Execute(ItemOf(sender));

    private void Retry_Click(object sender, RoutedEventArgs e) => ViewModel.RetryCommand.Execute(ItemOf(sender));

    private void StartNow_Click(object sender, RoutedEventArgs e) => ViewModel.StartNowCommand.Execute(ItemOf(sender));

    private void MoveToFront_Click(object sender, RoutedEventArgs e) => ViewModel.MoveToFrontCommand.Execute(ItemOf(sender));

    private void Remove_Click(object sender, RoutedEventArgs e) => ViewModel.RemoveCommand.Execute(ItemOf(sender));

    private void RetryWithWindows_Click(object sender, RoutedEventArgs e) => ViewModel.RetryWithWindowsCommand.Execute(ItemOf(sender));

    private void OpenDestination_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item && Directory.Exists(item.Job.Destination))
        {
            var main = App.Current.Services.GetRequiredService<MainViewModel>();
            var navigation = App.Current.Services.GetRequiredService<INavigationService>();
            main.OpenInNewTab(navigation.FromPath(item.Job.Destination));
        }
    }
}
