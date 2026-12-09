using Windows.System;

namespace NexusExplorer.Services;

/// <summary>A key + modifier combination.</summary>
public sealed record KeyGesture(VirtualKey Key, VirtualKeyModifiers Modifiers = VirtualKeyModifiers.None)
{
    private static readonly Dictionary<VirtualKey, string> Names = new()
    {
        [VirtualKey.Back] = "Backspace",
        [VirtualKey.Escape] = "Esc",
        [VirtualKey.Delete] = "Delete",
        [VirtualKey.Insert] = "Insert",
        [VirtualKey.PageUp] = "PageUp",
        [VirtualKey.PageDown] = "PageDown",
        [(VirtualKey)186] = ";",
        [(VirtualKey)187] = "=",
        [(VirtualKey)188] = ",",
        [(VirtualKey)189] = "-",
        [(VirtualKey)190] = ".",
        [(VirtualKey)191] = "/",
        [(VirtualKey)192] = "`",
        [(VirtualKey)219] = "[",
        [(VirtualKey)220] = "\\",
        [(VirtualKey)221] = "]",
        [(VirtualKey)222] = "'",
    };

    /// <summary>Key display names that differ from the enum name, reversed for parsing.</summary>
    private static readonly Dictionary<string, VirtualKey> ParseNames =
        Names.ToDictionary(p => p.Value, p => p.Key, StringComparer.OrdinalIgnoreCase);

    public bool HasCtrl => Modifiers.HasFlag(VirtualKeyModifiers.Control);
    public bool HasShift => Modifiers.HasFlag(VirtualKeyModifiers.Shift);
    public bool HasAlt => Modifiers.HasFlag(VirtualKeyModifiers.Menu);

    public bool IsFunctionKey => Key is >= VirtualKey.F1 and <= VirtualKey.F24;

    /// <summary>True for keys that only modify others (Ctrl, Shift, Alt, Windows, lock keys).</summary>
    public bool IsModifierOnly => IsModifierKey(Key);

    public static bool IsModifierKey(VirtualKey key) => key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
        or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
        or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
        or VirtualKey.LeftWindows or VirtualKey.RightWindows
        or VirtualKey.CapitalLock or VirtualKey.NumberKeyLock or VirtualKey.Scroll;

    public override string ToString()
    {
        var parts = new List<string>(4);
        if (HasCtrl) parts.Add("Ctrl");
        if (HasShift) parts.Add("Shift");
        if (HasAlt) parts.Add("Alt");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    public static string KeyName(VirtualKey key)
    {
        if (Names.TryGetValue(key, out var name))
        {
            return name;
        }

        if (key is >= VirtualKey.Number0 and <= VirtualKey.Number9)
        {
            return ((int)(key - VirtualKey.Number0)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return key.ToString();
    }

    /// <summary>Parses text such as "Ctrl+Shift+P", "F2", "Alt+Left" or "Ctrl+/". Modifier order and case do not matter.</summary>
    public static bool TryParse(string? text, out KeyGesture gesture)
    {
        gesture = new KeyGesture(VirtualKey.None);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var tokens = text.Split('+', StringSplitOptions.TrimEntries);
        if (tokens.Length == 0 || tokens.Any(t => t.Length == 0))
        {
            return false;
        }

        var modifiers = VirtualKeyModifiers.None;
        foreach (var token in tokens[..^1])
        {
            var flag = token.ToLowerInvariant() switch
            {
                "ctrl" or "control" => VirtualKeyModifiers.Control,
                "shift" => VirtualKeyModifiers.Shift,
                "alt" or "menu" => VirtualKeyModifiers.Menu,
                _ => VirtualKeyModifiers.None,
            };
            if (flag == VirtualKeyModifiers.None || modifiers.HasFlag(flag))
            {
                return false;
            }

            modifiers |= flag;
        }

        if (!TryParseKey(tokens[^1], out var key) || IsModifierKey(key))
        {
            return false;
        }

        gesture = new KeyGesture(key, modifiers);
        return true;
    }

    private static bool TryParseKey(string token, out VirtualKey key)
    {
        if (ParseNames.TryGetValue(token, out key))
        {
            return true;
        }

        if (token.Length == 1 && char.IsAsciiDigit(token[0]))
        {
            key = VirtualKey.Number0 + (token[0] - '0');
            return true;
        }

        if (token.Length == 1 && char.IsAsciiLetter(token[0]))
        {
            key = VirtualKey.A + (char.ToUpperInvariant(token[0]) - 'A');
            return true;
        }

        // Enum names ("PageDown", "F5", "Left"); numbers are refused so "65" cannot sneak in a raw key code.
        return !char.IsAsciiDigit(token[0])
            && Enum.TryParse(token, ignoreCase: true, out key)
            && Enum.IsDefined(key)
            && key != VirtualKey.None;
    }
}

/// <summary>Where a shortcut works.</summary>
public enum ShortcutScope
{
    /// <summary>Anywhere in the window (except where a text box needs the key).</summary>
    Window,

    /// <summary>Only while the keyboard focus is in a file list, so Delete in the sidebar or a dialog never deletes files.</summary>
    FileList,
}

/// <summary>A named, documented command reachable from the keyboard.</summary>
public sealed record ShortcutDefinition(
    string Id,
    string Category,
    string Description,
    IReadOnlyList<KeyGesture> Gestures,
    ShortcutScope Scope = ShortcutScope.Window)
{
    public string GestureText => Gestures.Count == 0 ? "None" : string.Join("   or   ", Gestures.Select(g => g.ToString()));
}

/// <summary>Two commands that answer to the same keys.</summary>
public sealed record ShortcutConflict(KeyGesture Gesture, string FirstId, string SecondId);

/// <summary>The built-in shortcut set: the Windows Explorer keys plus NEXUS commands.</summary>
public static class ShortcutDefaults
{
    private const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control;
    private const VirtualKeyModifiers Shift = VirtualKeyModifiers.Shift;
    private const VirtualKeyModifiers Alt = VirtualKeyModifiers.Menu;
    private const ShortcutScope List = ShortcutScope.FileList;

    /// <summary>Commands that must always keep at least one shortcut, so the keyboard can never lock itself out.</summary>
    public static readonly IReadOnlySet<string> Required = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "palette.open" };

    public static IReadOnlyList<ShortcutDefinition> All { get; } =
    [
        new("tab.new", "Tabs", "New tab", [new(VirtualKey.T, Ctrl)]),
        new("tab.close", "Tabs", "Close tab", [new(VirtualKey.W, Ctrl), new(VirtualKey.F4, Ctrl)]),
        new("tab.reopen", "Tabs", "Reopen closed tab", [new(VirtualKey.T, Ctrl | Shift)]),
        new("tab.next", "Tabs", "Next tab", [new(VirtualKey.Tab, Ctrl), new(VirtualKey.PageDown, Ctrl)]),
        new("tab.previous", "Tabs", "Previous tab", [new(VirtualKey.Tab, Ctrl | Shift), new(VirtualKey.PageUp, Ctrl)]),
        new("window.new", "Tabs", "New window", [new(VirtualKey.N, Ctrl)]),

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

        new("edit.copy", "Files", "Copy", [new(VirtualKey.C, Ctrl)], List),
        new("edit.cut", "Files", "Cut", [new(VirtualKey.X, Ctrl)], List),
        new("edit.paste", "Files", "Paste", [new(VirtualKey.V, Ctrl)], List),
        new("edit.selectall", "Files", "Select all", [new(VirtualKey.A, Ctrl)], List),
        new("file.rename", "Files", "Rename", [new(VirtualKey.F2)], List),
        new("file.delete", "Files", "Move to Recycle Bin", [new(VirtualKey.Delete)], List),
        new("file.deletepermanent", "Files", "Delete permanently (asks first)", [new(VirtualKey.Delete, Shift)], List),
        new("file.copypath", "Files", "Copy path", [new(VirtualKey.C, Ctrl | Shift)], List),
        new("file.newfolder", "Files", "New folder", [new(VirtualKey.N, Ctrl | Shift)]),
        new("transfers.open", "Files", "Transfer Center", [new(VirtualKey.J, Ctrl | Shift)]),
        new("history.undo", "Files", "Undo the last file operation", [new(VirtualKey.Z, Ctrl)]),
        new("history.open", "Files", "History", [new(VirtualKey.H, Ctrl | Shift)]),

        new("help.shortcuts", "Help", "Keyboard shortcuts", [new(VirtualKey.F1), new((VirtualKey)191, Ctrl)]),
    ];
}

/// <summary>
/// The shortcut table with the user's changes applied. Pure data (no WinUI), so it is unit tested.
/// Overrides are stored per command as a list of gesture strings; an empty list turns the command's keys off.
/// </summary>
public sealed class ShortcutMap
{
    private readonly IReadOnlyList<ShortcutDefinition> _defaults;
    private readonly Dictionary<string, IReadOnlyList<KeyGesture>> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public ShortcutMap(IReadOnlyList<ShortcutDefinition> defaults, IReadOnlyDictionary<string, List<string>>? saved = null)
    {
        _defaults = defaults;
        if (saved is not null)
        {
            Load(saved);
        }

        Definitions = Build();
    }

    /// <summary>Effective definitions, in default order.</summary>
    public IReadOnlyList<ShortcutDefinition> Definitions { get; private set; }

    /// <summary>Saved entries that were dropped while loading (unknown command, bad text, reserved keys).</summary>
    public List<string> LoadProblems { get; } = [];

    public ShortcutDefinition? Find(string id) =>
        Definitions.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    public ShortcutDefinition? FindDefault(string id) =>
        _defaults.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    public bool IsCustomized(string id) => _overrides.ContainsKey(id);

    /// <summary>
    /// Why a gesture cannot be a shortcut, or null when it can. Keeps Windows' own keys, keys that type
    /// text or move the selection, and AltGr combinations free.
    /// </summary>
    public static string? GetReservedReason(KeyGesture gesture)
    {
        if (gesture.IsModifierOnly || gesture.Key == VirtualKey.None)
        {
            return "Ctrl, Shift and Alt need another key with them.";
        }

        if (gesture.Key is VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            return "The Windows key belongs to Windows.";
        }

        if (gesture.HasAlt && !gesture.HasCtrl && gesture.Key is VirtualKey.F4 or VirtualKey.Tab or VirtualKey.Escape or VirtualKey.Space)
        {
            return $"Windows uses {gesture} itself.";
        }

        if (gesture.HasCtrl && gesture.Key == VirtualKey.Escape)
        {
            return $"Windows uses {gesture} itself (Start menu or Task Manager).";
        }

        if (gesture.Key == VirtualKey.F10 && !gesture.HasCtrl && !gesture.HasAlt)
        {
            return "F10 and Shift+F10 open menus.";
        }

        if (gesture.HasCtrl && gesture.HasAlt && !gesture.IsFunctionKey)
        {
            return "Ctrl+Alt types characters (AltGr) on many keyboards.";
        }

        if (!gesture.HasCtrl && !gesture.HasAlt
            && !gesture.IsFunctionKey && gesture.Key is not (VirtualKey.Delete or VirtualKey.Insert))
        {
            return "Without Ctrl or Alt, only F-keys, Delete and Insert can be shortcuts. Other keys type text, move the selection or work dialogs.";
        }

        return null;
    }

    /// <summary>Commands other than <paramref name="exceptId"/> that already use <paramref name="gesture"/>.</summary>
    public IReadOnlyList<ShortcutDefinition> FindOwners(KeyGesture gesture, string? exceptId = null) =>
        Definitions.Where(d => !string.Equals(d.Id, exceptId, StringComparison.OrdinalIgnoreCase) && d.Gestures.Contains(gesture)).ToList();

    /// <summary>Every gesture bound to more than one command (each pair once).</summary>
    public IReadOnlyList<ShortcutConflict> FindConflicts()
    {
        var conflicts = new List<ShortcutConflict>();
        for (var i = 0; i < Definitions.Count; i++)
        {
            foreach (var gesture in Definitions[i].Gestures.Distinct())
            {
                for (var j = i + 1; j < Definitions.Count; j++)
                {
                    if (Definitions[j].Gestures.Contains(gesture))
                    {
                        conflicts.Add(new ShortcutConflict(gesture, Definitions[i].Id, Definitions[j].Id));
                    }
                }
            }
        }

        return conflicts;
    }

    /// <summary>
    /// Replaces a command's gestures. Returns an error and changes nothing when a gesture is reserved,
    /// the command is unknown, or a required command would lose all its keys. Conflicts are not refused
    /// here: callers ask the user first, then use <see cref="Assign"/> to move a gesture.
    /// </summary>
    public string? TrySet(string id, IReadOnlyList<KeyGesture> gestures)
    {
        var original = FindDefault(id);
        if (original is null)
        {
            return $"There is no command \"{id}\".";
        }

        var distinct = gestures.Distinct().ToList();
        foreach (var gesture in distinct)
        {
            if (GetReservedReason(gesture) is { } reason)
            {
                return reason;
            }
        }

        if (distinct.Count == 0 && ShortcutDefaults.Required.Contains(original.Id))
        {
            return $"{original.Description} must keep at least one shortcut.";
        }

        if (distinct.SequenceEqual(original.Gestures))
        {
            _overrides.Remove(original.Id);
        }
        else
        {
            _overrides[original.Id] = distinct;
        }

        Definitions = Build();
        return null;
    }

    /// <summary>
    /// Adds <paramref name="gesture"/> to a command and takes it away from every other command that used it.
    /// Refused when that would leave a required command without keys.
    /// </summary>
    public string? Assign(string id, KeyGesture gesture)
    {
        if (Find(id) is not { } target)
        {
            return $"There is no command \"{id}\".";
        }

        if (GetReservedReason(gesture) is { } reason)
        {
            return reason;
        }

        var owners = FindOwners(gesture, id);
        foreach (var owner in owners)
        {
            if (ShortcutDefaults.Required.Contains(owner.Id) && owner.Gestures.Count == 1)
            {
                return $"{gesture} is the only shortcut for {owner.Description}; give it another one first.";
            }
        }

        foreach (var owner in owners)
        {
            _ = TrySet(owner.Id, owner.Gestures.Where(g => g != gesture).ToList());
        }

        return target.Gestures.Contains(gesture) ? null : TrySet(target.Id, [.. target.Gestures, gesture]);
    }

    public string? Remove(string id, KeyGesture gesture) =>
        Find(id) is { } definition
            ? TrySet(definition.Id, definition.Gestures.Where(g => g != gesture).ToList())
            : $"There is no command \"{id}\".";

    public void Reset(string id)
    {
        _overrides.Remove(id);
        Definitions = Build();
    }

    public void ResetAll()
    {
        _overrides.Clear();
        Definitions = Build();
    }

    /// <summary>The overrides in their saved form (command id to gesture strings).</summary>
    public Dictionary<string, List<string>> ExportOverrides() =>
        _overrides.ToDictionary(p => p.Key, p => p.Value.Select(g => g.ToString()).ToList(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Keys a text box uses itself: plain keys, and Ctrl with editing keys. Shift does not change the answer.</summary>
    public static bool IsTextEditingGesture(KeyGesture gesture)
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

    private void Load(IReadOnlyDictionary<string, List<string>> saved)
    {
        foreach (var (id, texts) in saved)
        {
            var original = FindDefault(id);
            if (original is null)
            {
                LoadProblems.Add($"Unknown command \"{id}\" ignored.");
                continue;
            }

            var gestures = new List<KeyGesture>();
            foreach (var text in texts ?? [])
            {
                if (!KeyGesture.TryParse(text, out var gesture))
                {
                    LoadProblems.Add($"\"{text}\" for {original.Id} is not a key combination; ignored.");
                }
                else if (GetReservedReason(gesture) is { } reason)
                {
                    LoadProblems.Add($"{gesture} for {original.Id} ignored: {reason}");
                }
                else if (!gestures.Contains(gesture))
                {
                    gestures.Add(gesture);
                }
            }

            if (gestures.Count == 0 && texts is { Count: > 0 })
            {
                // Every saved key was bad: keep the defaults rather than silently turning the command off.
                continue;
            }

            if (gestures.Count == 0 && ShortcutDefaults.Required.Contains(original.Id))
            {
                LoadProblems.Add($"{original.Id} must keep a shortcut; default restored.");
                continue;
            }

            _overrides[original.Id] = gestures;
        }
    }

    private IReadOnlyList<ShortcutDefinition> Build() =>
        _defaults.Select(d => _overrides.TryGetValue(d.Id, out var custom) ? d with { Gestures = custom } : d).ToList();
}
