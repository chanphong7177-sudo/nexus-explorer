using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace NexusExplorer.Views;

/// <summary>
/// Shortcut reference and editor: add a key (recorded from the keyboard), remove a key, reset one
/// command or all. Reserved keys are refused with the reason; a key that another command uses is only
/// moved after the user confirms.
/// </summary>
public sealed partial class ShortcutsView : UserControl
{
    private readonly IShortcutService _shortcuts;
    private string? _capturingId;
    private Button? _captureButton;
    private Action? _pendingAction;

    public ShortcutsView(IShortcutService shortcuts)
    {
        _shortcuts = shortcuts;
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
        Unloaded += (_, _) => StopCapture();
        BuildRows();
        ShowConflicts();
    }

    private void BuildRows()
    {
        Rows.Children.Clear();
        var filter = FilterBox.Text.Trim();
        foreach (var definition in _shortcuts.Definitions)
        {
            if (filter.Length > 0
                && !definition.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !definition.Category.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !definition.GestureText.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Rows.Children.Add(BuildRow(definition));
        }

        ResetAllButton.IsEnabled = _shortcuts.Definitions.Any(d => _shortcuts.Map.IsCustomized(d.Id));
    }

    private Grid BuildRow(ShortcutDefinition definition)
    {
        var row = new Grid
        {
            Padding = new Thickness(0, 6, 0, 6),
            ColumnSpacing = 8,
            BorderBrush = (Brush)Application.Current.Resources["NexusDividerBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var category = new TextBlock { Text = definition.Category, VerticalAlignment = VerticalAlignment.Center };
        category.Style = (Style)Application.Current.Resources["NexusTertiaryTextStyle"];
        row.Children.Add(category);

        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock
        {
            Text = definition.Description,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["NexusBodyTextStyle"],
        });
        var notes = new List<string>();
        if (definition.Scope == ShortcutScope.FileList) notes.Add("file list");
        if (_shortcuts.Map.IsCustomized(definition.Id)) notes.Add("changed");
        if (notes.Count > 0)
        {
            title.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", notes),
                Style = (Style)Application.Current.Resources["NexusCaptionTextStyle"],
            });
        }

        Grid.SetColumn(title, 1);
        row.Children.Add(title);

        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var gesture in definition.Gestures)
        {
            var chip = new Button
            {
                Content = gesture.ToString(),
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                Padding = new Thickness(8, 2, 8, 3),
                MinWidth = 0,
            };
            ToolTipService.SetToolTip(chip, $"Remove {gesture}");
            chip.Click += (_, _) => Remove(definition.Id, gesture);
            keys.Children.Add(chip);
        }

        if (definition.Gestures.Count == 0)
        {
            keys.Children.Add(new TextBlock
            {
                Text = "None",
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["NexusTertiaryTextStyle"],
            });
        }

        var add = new Button { Content = "+", Padding = new Thickness(8, 2, 8, 3), MinWidth = 0 };
        ToolTipService.SetToolTip(add, "Add a shortcut: click, then press the keys");
        add.Click += (_, _) => StartCapture(definition.Id, add);
        keys.Children.Add(add);

        if (_shortcuts.Map.IsCustomized(definition.Id))
        {
            var reset = new Button { Content = "Reset", Padding = new Thickness(8, 2, 8, 3), MinWidth = 0 };
            ToolTipService.SetToolTip(reset, "Back to " + (_shortcuts.Map.FindDefault(definition.Id)?.GestureText ?? "the default"));
            reset.Click += (_, _) =>
            {
                _shortcuts.Reset(definition.Id);
                Refresh($"{definition.Description}: default keys restored.", InfoBarSeverity.Success);
            };
            keys.Children.Add(reset);
        }

        Grid.SetColumn(keys, 2);
        row.Children.Add(keys);
        return row;
    }

    // ----- Recording a key -------------------------------------------------------------------

    private void StartCapture(string id, Button button)
    {
        StopCapture();
        _capturingId = id;
        _captureButton = button;
        _shortcuts.IsCapturing = true;
        button.Content = "Press keys… (Esc cancels)";
        button.Focus(FocusState.Programmatic);
    }

    private void StopCapture()
    {
        if (_captureButton is not null)
        {
            _captureButton.Content = "+";
        }

        _capturingId = null;
        _captureButton = null;
        _shortcuts.IsCapturing = false;
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_capturingId is not { } id)
        {
            return;
        }

        // Eat every key while recording so Enter, Space and Esc do not press buttons or close the dialog.
        e.Handled = true;
        var key = e.Key;
        if (KeyGesture.IsModifierKey(key))
        {
            return;
        }

        if (key == VirtualKey.Escape && CurrentModifiers() == VirtualKeyModifiers.None)
        {
            StopCapture();
            return;
        }

        var gesture = new KeyGesture(key, CurrentModifiers());
        StopCapture();
        TryAssign(id, gesture);
    }

    private static VirtualKeyModifiers CurrentModifiers()
    {
        var modifiers = VirtualKeyModifiers.None;
        if (IsDown(VirtualKey.Control)) modifiers |= VirtualKeyModifiers.Control;
        if (IsDown(VirtualKey.Shift)) modifiers |= VirtualKeyModifiers.Shift;
        if (IsDown(VirtualKey.Menu)) modifiers |= VirtualKeyModifiers.Menu;
        return modifiers;
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void TryAssign(string id, KeyGesture gesture)
    {
        var target = _shortcuts.Map.Find(id);
        if (target is null)
        {
            return;
        }

        if (ShortcutMap.GetReservedReason(gesture) is { } reason)
        {
            Show($"{gesture} can't be used. {reason}", InfoBarSeverity.Warning);
            return;
        }

        if (target.Gestures.Contains(gesture))
        {
            Show($"{target.Description} already uses {gesture}.", InfoBarSeverity.Informational);
            return;
        }

        var owners = _shortcuts.Map.FindOwners(gesture, id);
        if (owners.Count > 0)
        {
            var names = string.Join(", ", owners.Select(o => o.Description));
            Show($"{gesture} is used by {names}. Move it to {target.Description}?", InfoBarSeverity.Warning,
                "Move it", () => Commit(_shortcuts.Assign(id, gesture), $"{gesture} now runs {target.Description}."));
            return;
        }

        Commit(_shortcuts.Assign(id, gesture), $"{gesture} now runs {target.Description}.");
    }

    private void Remove(string id, KeyGesture gesture)
    {
        var name = _shortcuts.Map.Find(id)?.Description ?? id;
        Commit(_shortcuts.Remove(id, gesture), $"{gesture} removed from {name}.");
    }

    private void Commit(string? error, string success)
    {
        if (error is not null)
        {
            Show(error, InfoBarSeverity.Warning);
            return;
        }

        Refresh(success, InfoBarSeverity.Success);
    }

    private void Refresh(string message, InfoBarSeverity severity)
    {
        BuildRows();
        Show(message, severity);
        ShowConflicts();
    }

    // ----- Messages ----------------------------------------------------------------------------

    private void Show(string message, InfoBarSeverity severity, string? actionText = null, Action? action = null)
    {
        _pendingAction = action;
        Status.Message = message;
        Status.Severity = severity;
        StatusAction.Content = actionText;
        StatusAction.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        Status.IsOpen = true;
    }

    /// <summary>Conflicts can only come from a hand-edited settings file; the editor never creates them.</summary>
    private void ShowConflicts()
    {
        var conflicts = _shortcuts.Map.FindConflicts();
        if (conflicts.Count == 0)
        {
            return;
        }

        string Name(string id) => _shortcuts.Map.Find(id)?.Description ?? id;
        var text = string.Join("; ", conflicts.Select(c => $"{c.Gesture}: {Name(c.FirstId)} and {Name(c.SecondId)}"));
        Show("Keys used twice (only one of the commands will run): " + text, InfoBarSeverity.Warning);
    }

    private void StatusAction_Click(object sender, RoutedEventArgs e)
    {
        var action = _pendingAction;
        _pendingAction = null;
        action?.Invoke();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => BuildRows();

    private void ResetAll_Click(object sender, RoutedEventArgs e) =>
        Show("Undo every change and go back to the built-in shortcuts?", InfoBarSeverity.Warning, "Reset all", () =>
        {
            _shortcuts.ResetAll();
            Refresh("All shortcuts are back to the built-in keys.", InfoBarSeverity.Success);
        });
}
