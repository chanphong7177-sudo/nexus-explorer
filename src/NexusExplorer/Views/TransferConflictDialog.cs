using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace NexusExplorer.Views;

/// <summary>
/// Asks what to do with an item that already exists at the destination. Both items are shown side by
/// side (size, date, and on request whether the contents are identical). Nothing is overwritten:
/// Replace sends the existing item to the Recycle Bin. Esc or closing the dialog skips the item.
/// </summary>
public static class TransferConflictDialog
{
    public static async Task<ConflictResolution> ShowAsync(XamlRoot root, ElementTheme theme, ConflictRequest request)
    {
        var conflict = request.Conflict;
        var name = Path.GetFileName(conflict.DestinationPath);
        var folder = Path.GetFileName(Path.GetDirectoryName(conflict.DestinationPath) ?? string.Empty);
        var cancelled = false;

        var panel = new StackPanel { Spacing = 14, MaxWidth = 560 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = conflict.DestinationIsFolder == conflict.SourceIsFolder
                ? $"“{name}” already exists in “{(string.IsNullOrEmpty(folder) ? conflict.DestinationPath : folder)}”."
                : $"A {(conflict.DestinationIsFolder ? "folder" : "file")} named “{name}” is already there. A {(conflict.SourceIsFolder ? "folder" : "file")} can’t replace it; skip it or keep both.",
        });

        var compare = new Grid { ColumnSpacing = 12 };
        compare.ColumnDefinitions.Add(new ColumnDefinition());
        compare.ColumnDefinitions.Add(new ColumnDefinition());
        var newer = conflict.SourceModified > conflict.DestinationModified;
        var incoming = Card("Incoming", conflict.SourcePath, conflict.SourceIsFolder, conflict.SourceSize, conflict.SourceModified,
            conflict.SourceModified != conflict.DestinationModified ? (newer ? "Newer" : "Older") : null);
        var existing = Card("Already there", conflict.DestinationPath, conflict.DestinationIsFolder, conflict.DestinationSize, conflict.DestinationModified,
            conflict.SourceModified != conflict.DestinationModified ? (newer ? "Older" : "Newer") : null);
        Grid.SetColumn(existing, 1);
        compare.Children.Add(incoming);
        compare.Children.Add(existing);
        panel.Children.Add(compare);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var verdict = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
        if (!conflict.SourceIsFolder && !conflict.DestinationIsFolder)
        {
            var check = new Button { Content = "Check if contents are identical" };
            check.Click += async (_, _) =>
            {
                check.IsEnabled = false;
                verdict.Text = "Comparing…";
                try
                {
                    var same = conflict.SourceSize == conflict.DestinationSize
                        && await Task.Run(() => TransferEngine.SameContent(conflict.SourcePath, conflict.DestinationPath, CancellationToken.None));
                    verdict.Text = same ? "Identical contents: skipping loses nothing." : "The contents are different.";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    verdict.Text = $"Couldn’t compare: {ex.Message}";
                }
            };
            tools.Children.Add(check);
        }

        tools.Children.Add(verdict);
        panel.Children.Add(tools);

        CheckBox? all = null;
        if (request.Remaining > 1)
        {
            all = new CheckBox { Content = $"Do this for the other conflicts in this transfer ({request.Remaining - 1:N0} known so far)" };
            panel.Children.Add(all);
        }

        var stop = new HyperlinkButton { Content = "Cancel the whole transfer", Padding = new Thickness(0) };
        panel.Children.Add(stop);

        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            FontSize = 12,
            Text = "Replace sends the existing item to the Recycle Bin. Rename incoming keeps both, adding a number to the new one.",
        });

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            RequestedTheme = theme,
            Title = conflict.SourceIsFolder || conflict.DestinationIsFolder ? "Name already used" : "Replace or skip?",
            Content = panel,
            PrimaryButtonText = "Replace",
            IsPrimaryButtonEnabled = conflict.CanReplace,
            SecondaryButtonText = "Rename incoming",
            CloseButtonText = "Skip",
            DefaultButton = ContentDialogButton.Close,
        };
        stop.Click += (_, _) =>
        {
            cancelled = true;
            dialog.Hide();
        };

        var result = await dialog.ShowAsync();
        if (cancelled)
        {
            return new ConflictResolution(ConflictChoice.CancelTransfer);
        }

        var choice = result switch
        {
            ContentDialogResult.Primary => ConflictChoice.Replace,
            ContentDialogResult.Secondary => ConflictChoice.KeepBoth,
            _ => ConflictChoice.Skip,
        };
        return new ConflictResolution(choice, all?.IsChecked == true);
    }

    private static Border Card(string heading, string path, bool isFolder, long size, DateTime modified, string? badge)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new TextBlock { Text = badge is null ? heading : $"{heading} · {badge}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        stack.Children.Add(new TextBlock { Text = Path.GetDirectoryName(path) ?? path, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.7, FontSize = 12 });
        stack.Children.Add(new TextBlock { Text = isFolder ? "Folder" : Format.Bytes(size) });
        stack.Children.Add(new TextBlock { Text = modified == default ? string.Empty : $"Modified {Format.Date(new DateTimeOffset(modified))}", Opacity = 0.85 });
        ToolTipService.SetToolTip(stack, path);
        return new Border
        {
            Child = stack,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Application.Current.Resources.TryGetValue("NexusBorderBrush", out var brush) && brush is Brush b
                ? b
                : new SolidColorBrush(Microsoft.UI.Colors.Gray),
        };
    }
}
