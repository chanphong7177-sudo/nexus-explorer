using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace NexusExplorer.Views;

/// <summary>Small modal dialogs used by file operations.</summary>
public static class Dialogs
{
    /// <summary>
    /// Asks for a new name. <paramref name="submit"/> performs the rename and returns null on success
    /// or a message; on failure the dialog stays open with the message so the user can correct it.
    /// </summary>
    public static async Task PromptRenameAsync(
        XamlRoot root,
        string title,
        string currentName,
        bool isFolder,
        Func<string, string?> validate,
        Func<string, Task<string?>> submit)
    {
        var box = new TextBox
        {
            Text = currentName,
            AcceptsReturn = false,
            MinWidth = 360,
        };
        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            Visibility = Visibility.Collapsed,
        };

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new StackPanel { Spacing = 8, Children = { box, error } },
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };

        void ShowError(string? message)
        {
            error.Text = message ?? string.Empty;
            error.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            dialog.IsPrimaryButtonEnabled = validate(box.Text) is null;
        }

        box.TextChanged += (_, _) => ShowError(validate(box.Text) is { } m && box.Text.Length > 0 ? m : null);
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            // Select the name without its extension, like Explorer, so typing keeps the file type.
            var stemLength = isFolder ? currentName.Length : Path.GetFileNameWithoutExtension(currentName).Length;
            box.Select(0, stemLength > 0 ? stemLength : currentName.Length);
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var message = await submit(box.Text);
                if (message is not null)
                {
                    args.Cancel = true; // keep the dialog open
                    ShowError(message);
                }
            }
            finally
            {
                deferral.Complete();
            }
        };

        await dialog.ShowAsync();
    }

    /// <summary>Yes/no confirmation. Returns true when the user chose <paramref name="confirmText"/>.</summary>
    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string confirmText)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            PrimaryButtonText = confirmText,
            CloseButtonText = "Cancel",
            // Cancel is the default: Enter must never confirm something irreversible by accident.
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };

        // ContentDialog gives keyboard focus to the first button (the destructive one) by default,
        // so a stray Space would confirm. Move focus to Cancel as soon as the dialog opens.
        dialog.Opened += (_, _) =>
        {
            if (FindDescendant(dialog, "CloseButton") is Control cancel)
            {
                cancel.Focus(FocusState.Programmatic);
            }
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Asks for one line of text. Returns the trimmed text, or null when cancelled.</summary>
    public static async Task<string?> PromptTextAsync(XamlRoot root, string title, string label, string initialText, string confirmText)
    {
        var box = new TextBox { Header = label, Text = initialText, MinWidth = 360, AcceptsReturn = false };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = box,
            PrimaryButtonText = confirmText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(initialText),
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };

        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(box.Text);
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text)
            ? box.Text.Trim()
            : null;
    }

    /// <summary>The Windows folder picker. Returns the chosen folder, or null when cancelled.</summary>
    public static async Task<string?> PickFolderAsync(XamlRoot root)
    {
        if (root.ContentIslandEnvironment is not { } environment)
        {
            return null;
        }

        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(environment.AppWindowId);
        var result = await picker.PickSingleFolderAsync();
        return result?.Path;
    }

    private static FrameworkElement? FindDescendant(DependencyObject parent, string name)
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe && fe.Name == name)
            {
                return fe;
            }

            if (FindDescendant(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
