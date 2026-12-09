using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace NexusExplorer.Services;

public interface IShortcutService
{
    /// <summary>Effective shortcuts (defaults with the user's changes).</summary>
    IReadOnlyList<ShortcutDefinition> Definitions { get; }

    /// <summary>The table behind <see cref="Definitions"/>; edit it through the methods below so changes are saved.</summary>
    ShortcutMap Map { get; }

    /// <summary>Raised after any change to the shortcut table (already saved and re-attached).</summary>
    event EventHandler? Changed;

    /// <summary>Creates keyboard accelerators on <paramref name="root"/> that run registry commands by id.</summary>
    void Attach(UIElement root, ICommandRegistry registry);

    /// <summary>The first gesture of a command ("Ctrl+Shift+N"), or an empty string.</summary>
    string GetGestureText(string commandId);

    /// <summary>
    /// True while a modal surface (Command Center, dialogs) owns the keyboard: window shortcuts are
    /// ignored except the Command Center toggle.
    /// </summary>
    bool IsSuspended { get; set; }

    /// <summary>True while the shortcut editor records a key: every shortcut is ignored, the Command Center too.</summary>
    bool IsCapturing { get; set; }

    /// <summary>Gives <paramref name="gesture"/> to a command, taking it from any other command. Returns an error or null.</summary>
    string? Assign(string commandId, KeyGesture gesture);

    string? Remove(string commandId, KeyGesture gesture);

    void Reset(string commandId);

    void ResetAll();
}

/// <summary>
/// Central registry of keyboard shortcuts. Definitions are data (<see cref="ShortcutDefaults"/>); the user's
/// changes live in settings.json; commands come from the command registry, so every key runs the same
/// guarded path as the Command Center.
/// </summary>
public sealed class ShortcutService : IShortcutService
{
    private readonly ISettingsService _settings;
    private readonly IAppLogger _log;
    private readonly List<KeyboardAccelerator> _attached = [];
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
    private UIElement? _root;
    private ICommandRegistry? _registry;

    public ShortcutService(ISettingsService settings, IAppLogger log)
    {
        _settings = settings;
        _log = log;
        Map = new ShortcutMap(ShortcutDefaults.All, settings.Current.ShortcutOverrides);
        foreach (var problem in Map.LoadProblems)
        {
            log.Warn("Shortcut settings: " + problem);
        }
    }

    public ShortcutMap Map { get; }

    public IReadOnlyList<ShortcutDefinition> Definitions => Map.Definitions;

    public event EventHandler? Changed;

    public bool IsSuspended { get; set; }

    public bool IsCapturing { get; set; }

    public string GetGestureText(string commandId) =>
        Map.Find(commandId) is { Gestures: [var first, ..] } ? first.ToString() : string.Empty;

    public string? Assign(string commandId, KeyGesture gesture) => Apply(Map.Assign(commandId, gesture));

    public string? Remove(string commandId, KeyGesture gesture) => Apply(Map.Remove(commandId, gesture));

    public void Reset(string commandId)
    {
        Map.Reset(commandId);
        Apply(null);
    }

    public void ResetAll()
    {
        Map.ResetAll();
        Apply(null);
    }

    private string? Apply(string? error)
    {
        if (error is not null)
        {
            return error;
        }

        _settings.Current.ShortcutOverrides = Map.ExportOverrides();
        _settings.Save();
        Rebuild();
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public void Attach(UIElement root, ICommandRegistry registry)
    {
        _root = root;
        _registry = registry;
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Rebuild();
    }

    private void Rebuild()
    {
        if (_root is not { } root || _registry is not { } registry)
        {
            return;
        }

        foreach (var old in _attached)
        {
            root.KeyboardAccelerators.Remove(old);
        }

        _attached.Clear();
        foreach (var definition in Definitions)
        {
            foreach (var gesture in definition.Gestures)
            {
                var accelerator = new KeyboardAccelerator { Key = gesture.Key, Modifiers = gesture.Modifiers };
                var id = definition.Id;
                var scope = definition.Scope;
                accelerator.Invoked += (_, args) => OnInvoked(args, id, scope, gesture, root, registry);
                root.KeyboardAccelerators.Add(accelerator);
                _attached.Add(accelerator);
            }
        }
    }

    private async void OnInvoked(KeyboardAcceleratorInvokedEventArgs args, string id, ShortcutScope scope, KeyGesture gesture,
        UIElement root, ICommandRegistry registry)
    {
        if (IsCapturing || (IsSuspended && id != "palette.open"))
        {
            return;
        }

        var focused = root.XamlRoot is { } xamlRoot ? FocusManager.GetFocusedElement(xamlRoot) as DependencyObject : null;

        // Typing wins: in a text box, Ctrl+Z undoes typing and Delete deletes characters, not files.
        if (focused is TextBox or PasswordBox or RichEditBox or NumberBox or AutoSuggestBox
            && (scope == ShortcutScope.FileList || ShortcutMap.IsTextEditingGesture(gesture)))
        {
            return;
        }

        // File-list keys (Delete, F2, Ctrl+C...) only act on the list that has the focus.
        if (scope == ShortcutScope.FileList && !IsInsideFileList(focused))
        {
            return;
        }

        args.Handled = true;

        // A held key repeats; never start the same command again while it is still running (a delete
        // that is still asking, a paste that is still queuing).
        if (!_running.Add(id))
        {
            return;
        }

        try
        {
            await registry.ExecuteAsync(id, recordUse: false);
        }
        catch (Exception ex)
        {
            _log.Warn($"Shortcut {gesture} ({id}) failed.", ex);
        }
        finally
        {
            _running.Remove(id);
        }
    }

    private static bool IsInsideFileList(DependencyObject? element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Views.FileBrowserView)
            {
                return true;
            }
        }

        return false;
    }
}
