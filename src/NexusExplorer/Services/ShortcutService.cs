using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace NexusExplorer.Services;

/// <summary>A key + modifier combination.</summary>
public sealed record KeyGesture(VirtualKey Key, VirtualKeyModifiers Modifiers = VirtualKeyModifiers.None)
{
    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(VirtualKeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(VirtualKeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(VirtualKeyModifiers.Menu)) parts.Add("Alt");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    private static string KeyName(VirtualKey key) => key switch
    {
        VirtualKey.Left => "Left",
        VirtualKey.Right => "Right",
        VirtualKey.Up => "Up",
        VirtualKey.Number1 => "1",
        VirtualKey.Number2 => "2",
        VirtualKey.Number3 => "3",
        (VirtualKey)191 => "/",
        _ => key.ToString(),
    };
}

/// <summary>A named, documented command reachable from the keyboard.</summary>
public sealed record ShortcutDefinition(string Id, string Category, string Description, IReadOnlyList<KeyGesture> Gestures)
{
    public string GestureText => string.Join("   or   ", Gestures.Select(g => g.ToString()));
}

public interface IShortcutService
{
    IReadOnlyList<ShortcutDefinition> Definitions { get; }

    /// <summary>Creates keyboard accelerators on <paramref name="root"/> for every definition that has a command.</summary>
    void Attach(UIElement root, IReadOnlyDictionary<string, ICommand> commands);

    /// <summary>Creates keyboard accelerators on <paramref name="root"/> that run registry commands by id.</summary>
    void Attach(UIElement root, ICommandRegistry registry);

    /// <summary>The first gesture of a command ("Ctrl+Shift+N"), or an empty string.</summary>
    string GetGestureText(string commandId);

    /// <summary>
    /// True while a modal surface (Command Center, dialogs) owns the keyboard: window shortcuts are
    /// ignored except the Command Center toggle.
    /// </summary>
    bool IsSuspended { get; set; }
}

/// <summary>
/// Central registry of keyboard shortcuts. Definitions are data; commands are supplied by the
/// window that owns them, so new features register a shortcut by adding one line here and
/// one command mapping.
/// </summary>
public sealed class ShortcutService : IShortcutService
{
    private const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control;
    private const VirtualKeyModifiers Shift = VirtualKeyModifiers.Shift;
    private const VirtualKeyModifiers Alt = VirtualKeyModifiers.Menu;

    public IReadOnlyList<ShortcutDefinition> Definitions { get; } =
    [
        new("tab.new", "Tabs", "New tab", [new(VirtualKey.T, Ctrl)]),
        new("tab.close", "Tabs", "Close tab", [new(VirtualKey.W, Ctrl), new(VirtualKey.F4, Ctrl)]),
        new("tab.reopen", "Tabs", "Reopen closed tab", [new(VirtualKey.T, Ctrl | Shift)]),
        new("tab.next", "Tabs", "Next tab", [new(VirtualKey.Tab, Ctrl), new(VirtualKey.PageDown, Ctrl)]),
        new("tab.previous", "Tabs", "Previous tab", [new(VirtualKey.Tab, Ctrl | Shift), new(VirtualKey.PageUp, Ctrl)]),

        new("nav.back", "Navigation", "Back", [new(VirtualKey.Left, Alt)]),
        new("nav.forward", "Navigation", "Forward", [new(VirtualKey.Right, Alt)]),
        new("nav.up", "Navigation", "Up one level", [new(VirtualKey.Up, Alt)]),
        new("nav.refresh", "Navigation", "Refresh", [new(VirtualKey.F5), new(VirtualKey.R, Ctrl)]),
        new("nav.home", "Navigation", "Go to Home", [new(VirtualKey.Home, Alt)]),

        new("search.focus", "Search", "Search or filter the current folder", [new(VirtualKey.K, Ctrl), new(VirtualKey.F, Ctrl), new(VirtualKey.E, Ctrl)]),
        new("palette.open", "Commands", "Command Center", [new(VirtualKey.P, Ctrl | Shift)]),

        new("view.grid", "View", "Grid view", [new(VirtualKey.Number1, Ctrl | Shift)]),
        new("view.list", "View", "List view", [new(VirtualKey.Number2, Ctrl | Shift)]),
        new("view.details", "View", "Details view", [new(VirtualKey.Number3, Ctrl | Shift)]),
        new("layout.sidebar", "View", "Show or hide sidebar", [new(VirtualKey.B, Ctrl)]),
        new("layout.inspector", "View", "Show or hide details and preview", [new(VirtualKey.I, Ctrl), new(VirtualKey.P, Alt)]),
        new("layout.dualpane", "View", "Show or hide second pane", [new(VirtualKey.D, Ctrl | Shift)]),
        new("layout.switchpane", "View", "Switch between panes", [new(VirtualKey.F6)]),
        new("theme.toggle", "View", "Toggle light / dark theme", [new(VirtualKey.L, Ctrl | Shift)]),
        new("view.hidden", "View", "Show or hide hidden items", [new(VirtualKey.H, Ctrl)]),
        new("file.newfolder", "Files", "New folder", [new(VirtualKey.N, Ctrl | Shift)]),
        new("transfers.open", "Files", "Transfer Center", [new(VirtualKey.J, Ctrl | Shift)]),
        new("history.undo", "Files", "Undo the last file operation", [new(VirtualKey.Z, Ctrl)]),
        new("history.open", "Files", "History", [new(VirtualKey.H, Ctrl | Shift)]),

        new("help.shortcuts", "Help", "Keyboard shortcuts", [new(VirtualKey.F1), new((VirtualKey)191, Ctrl)]),
    ];

    public string GetGestureText(string commandId) =>
        Definitions.FirstOrDefault(d => string.Equals(d.Id, commandId, StringComparison.OrdinalIgnoreCase)) is { Gestures: [var first, ..] }
            ? first.ToString()
            : string.Empty;

    public bool IsSuspended { get; set; }

    public void Attach(UIElement root, ICommandRegistry registry)
    {
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        foreach (var definition in Definitions)
        {
            var id = definition.Id;
            foreach (var gesture in definition.Gestures)
            {
                var accelerator = new KeyboardAccelerator { Key = gesture.Key, Modifiers = gesture.Modifiers };
                accelerator.Invoked += (sender, args) =>
                {
                    if (IsSuspended && id != "palette.open")
                    {
                        return;
                    }

                    // Typing wins: in a text box, Ctrl+Z undoes typing, not a file operation.
                    if (IsTextEditingGesture(gesture) && IsTextInputFocused(root))
                    {
                        return;
                    }

                    args.Handled = true;
                    var pending = registry.ExecuteAsync(id, recordUse: false);
                };
                root.KeyboardAccelerators.Add(accelerator);
            }
        }
    }

    /// <summary>Keys a text box uses itself: plain keys, and Ctrl with editing keys.</summary>
    internal static bool IsTextEditingGesture(KeyGesture gesture)
    {
        var modifiers = gesture.Modifiers & ~VirtualKeyModifiers.Shift;
        if (modifiers == VirtualKeyModifiers.None)
        {
            return gesture.Key is not (>= VirtualKey.F1 and <= VirtualKey.F24) and not VirtualKey.Escape;
        }

        return modifiers == VirtualKeyModifiers.Control && gesture.Key is VirtualKey.Z or VirtualKey.Y or VirtualKey.A or VirtualKey.C
            or VirtualKey.V or VirtualKey.X or VirtualKey.Left or VirtualKey.Right or VirtualKey.Back or VirtualKey.Delete
            or VirtualKey.Home or VirtualKey.End;
    }

    private static bool IsTextInputFocused(UIElement root) =>
        root.XamlRoot is { } xamlRoot
        && FocusManager.GetFocusedElement(xamlRoot) is TextBox or PasswordBox or RichEditBox or NumberBox;

    public void Attach(UIElement root, IReadOnlyDictionary<string, ICommand> commands)
    {
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        foreach (var definition in Definitions)
        {
            if (!commands.TryGetValue(definition.Id, out var command))
            {
                continue;
            }

            foreach (var gesture in definition.Gestures)
            {
                var accelerator = new KeyboardAccelerator { Key = gesture.Key, Modifiers = gesture.Modifiers };
                accelerator.Invoked += (_, args) =>
                {
                    if (command.CanExecute(null))
                    {
                        command.Execute(null);
                    }

                    args.Handled = true;
                };
                root.KeyboardAccelerators.Add(accelerator);
            }
        }
    }
}
