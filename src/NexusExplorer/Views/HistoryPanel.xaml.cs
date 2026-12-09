using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NexusExplorer.Views;

/// <summary>The operation history with undo (title bar, Ctrl+Shift+H).</summary>
public sealed partial class HistoryPanel : UserControl
{
    public HistoryPanel()
    {
        ViewModel = App.Current.Services.GetRequiredService<HistoryViewModel>();
        InitializeComponent();
    }

    public HistoryViewModel ViewModel { get; }

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is HistoryItemViewModel item)
        {
            await ViewModel.UndoCommand.ExecuteAsync(item);
        }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = "Clear the history?",
            Content = "The list is emptied and its operations can no longer be undone. Your files are not touched.",
            PrimaryButtonText = "Clear history",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ClearCommand.ExecuteAsync(null);
        }
    }
}
