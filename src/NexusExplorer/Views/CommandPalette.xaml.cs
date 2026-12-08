using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace NexusExplorer.Views;

/// <summary>
/// Command Center sheet. Keeps keyboard focus in the query box: arrows move the selection,
/// Enter runs it, Esc (or a click outside) closes. Running a command closes the sheet first, so
/// dialogs the command opens (confirmations, rename) appear over the window, not over the sheet.
/// </summary>
public sealed partial class CommandPalette : UserControl
{
    private UIElement? _focusBefore;

    public CommandPalette()
    {
        InitializeComponent();
    }

    public CommandPaletteViewModel ViewModel { get; private set; } = null!;

    /// <summary>Raised with the id of the command to run, after the sheet has closed.</summary>
    public event EventHandler<string>? CommandInvoked;

    /// <summary>Raised when the sheet closes (by Esc, a click outside, or running a command).</summary>
    public event EventHandler? Closed;

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Initialize(CommandPaletteViewModel viewModel)
    {
        ViewModel = viewModel;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Bindings.Update();
        AnimationHelper.AttachSlideFade(Card, 0);
    }

    public void Open()
    {
        if (IsOpen)
        {
            QueryBox.Focus(FocusState.Keyboard);
            return;
        }

        _focusBefore = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as UIElement;
        MessageText.Text = string.Empty;
        ViewModel.Reset();
        Visibility = Visibility.Visible;
        AnimationHelper.PlayEntrance(Card);
        DispatcherQueue.TryEnqueue(() =>
        {
            QueryBox.Focus(FocusState.Keyboard);
            QueryBox.SelectAll();
            SyncSelection();
        });
    }

    public void Close(bool restoreFocus = true)
    {
        if (!IsOpen)
        {
            return;
        }

        Visibility = Visibility.Collapsed;
        if (restoreFocus && _focusBefore is Control control && control.XamlRoot is not null)
        {
            control.Focus(FocusState.Programmatic);
        }

        _focusBefore = null;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void Run(PaletteRow? row)
    {
        if (row?.Match is not { } match)
        {
            return;
        }

        if (!match.IsEnabled)
        {
            // Explain instead of silently doing nothing; keep the sheet open.
            MessageText.Text = match.DisabledReason ?? "Not available right now.";
            return;
        }

        Close(restoreFocus: true);
        CommandInvoked?.Invoke(this, match.Command.Id);
    }

    private void QueryBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        switch (e.Key)
        {
            case VirtualKey.Escape:
                Close();
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                Run(ViewModel.SelectedRow);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                ViewModel.MoveSelection(+1);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                ViewModel.MoveSelection(-1);
                e.Handled = true;
                break;
            case VirtualKey.PageDown:
                ViewModel.MoveSelection(+8);
                e.Handled = true;
                break;
            case VirtualKey.PageUp:
                ViewModel.MoveSelection(-8);
                e.Handled = true;
                break;
            case VirtualKey.Home when ctrl:
                ViewModel.SelectFirst();
                e.Handled = true;
                break;
            case VirtualKey.End when ctrl:
                ViewModel.SelectLast();
                e.Handled = true;
                break;
            case VirtualKey.Tab:
                // Keep focus inside the sheet.
                e.Handled = true;
                break;
        }

        if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape))
        {
            MessageText.Text = string.Empty;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommandPaletteViewModel.SelectedIndex))
        {
            SyncSelection();
        }
    }

    private void SyncSelection()
    {
        var index = ViewModel.SelectedIndex;
        if (Results.SelectedIndex != index)
        {
            Results.SelectedIndex = index;
        }

        if (index >= 0 && index < ViewModel.Rows.Count)
        {
            // Show the group header too when the first command of a group is selected.
            var target = index > 0 && ViewModel.Rows[index - 1].IsHeader ? ViewModel.Rows[index - 1] : ViewModel.Rows[index];
            Results.ScrollIntoView(target);
        }
    }

    private void Results_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PaletteRow { IsCommand: true } row)
        {
            ViewModel.SelectedIndex = ViewModel.Rows.IndexOf(row);
            Run(row);
        }
    }

    private void Results_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is PaletteRow row)
        {
            // Group headers are labels: not clickable, not focusable, no hover highlight.
            args.ItemContainer.IsHitTestVisible = row.IsCommand;
            args.ItemContainer.IsTabStop = row.IsCommand;
        }
    }

    private void Scrim_Tapped(object sender, TappedRoutedEventArgs e) => Close();

    private void Card_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // Clicks inside the card must not reach the scrim (which closes the sheet).
        e.Handled = true;
        QueryBox.Focus(FocusState.Programmatic);
    }
}
