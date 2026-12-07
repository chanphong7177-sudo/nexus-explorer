using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NexusExplorer.Views;

/// <summary>Body of the batch rename dialog: options on top, live preview of every new name below.</summary>
public sealed partial class BatchRenamePanel : UserControl
{
    public BatchRenamePanel(BatchRenameViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += (_, _) => PatternBox.Focus(FocusState.Programmatic);
    }

    public BatchRenameViewModel ViewModel { get; }

    /// <summary>
    /// Shows the dialog. Returns the result of the rename, or null when the user cancelled.
    /// The rename runs while the dialog stays open, so an error can be shown in place.
    /// </summary>
    public static async Task<BatchRenameResult?> ShowAsync(XamlRoot root, BatchRenameViewModel viewModel)
    {
        var panel = new BatchRenamePanel(viewModel);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Batch rename",
            Content = panel,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = viewModel.CanApply,
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 720.0;

        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BatchRenameViewModel.CanApply))
            {
                dialog.IsPrimaryButtonEnabled = viewModel.CanApply;
            }
        };

        BatchRenameResult? result = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (!viewModel.CanApply)
                {
                    args.Cancel = true;
                    return;
                }

                dialog.IsPrimaryButtonEnabled = false;
                result = await viewModel.ApplyAsync();
                if (result.Error is not null)
                {
                    args.Cancel = true;
                    viewModel.SummaryText = result.Error;
                    dialog.IsPrimaryButtonEnabled = viewModel.CanApply;
                }
            }
            finally
            {
                deferral.Complete();
            }
        };

        var choice = await dialog.ShowAsync();
        return choice == ContentDialogResult.Primary ? result : result is { Error: not null } failed ? failed : null;
    }
}
