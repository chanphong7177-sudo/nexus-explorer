using Windows.System;

namespace NexusExplorer.Tests.Commands;

public sealed class ShortcutMapTests
{
    private const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control;
    private const VirtualKeyModifiers Shift = VirtualKeyModifiers.Shift;
    private const VirtualKeyModifiers Alt = VirtualKeyModifiers.Menu;

    private static KeyGesture G(string text) =>
        KeyGesture.TryParse(text, out var gesture) ? gesture : throw new ArgumentException($"Bad gesture '{text}'.");

    [Theory]
    [InlineData("Ctrl+Shift+P", VirtualKey.P, Ctrl | Shift)]
    [InlineData("shift+ctrl+p", VirtualKey.P, Ctrl | Shift)]
    [InlineData("F2", VirtualKey.F2, VirtualKeyModifiers.None)]
    [InlineData("Alt+Left", VirtualKey.Left, Alt)]
    [InlineData("Ctrl+/", (VirtualKey)191, Ctrl)]
    [InlineData("Ctrl+1", VirtualKey.Number1, Ctrl)]
    [InlineData("Shift+Delete", VirtualKey.Delete, Shift)]
    [InlineData("Ctrl+PageDown", VirtualKey.PageDown, Ctrl)]
    public void Parses_and_round_trips(string text, VirtualKey key, VirtualKeyModifiers modifiers)
    {
        Assert.True(KeyGesture.TryParse(text, out var gesture));
        Assert.Equal(new KeyGesture(key, modifiers), gesture);
        Assert.True(KeyGesture.TryParse(gesture.ToString(), out var again));
        Assert.Equal(gesture, again);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Hyper+A")]
    [InlineData("Ctrl+65")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+NotAKey")]
    public void Refuses_bad_text(string text) => Assert.False(KeyGesture.TryParse(text, out _));

    [Theory]
    [InlineData("Alt+F4")]
    [InlineData("Alt+Tab")]
    [InlineData("Ctrl+Shift+Esc")]
    [InlineData("Ctrl+Esc")]
    [InlineData("F10")]
    [InlineData("Shift+F10")]
    [InlineData("A")]
    [InlineData("Shift+A")]
    [InlineData("Enter")]
    [InlineData("Tab")]
    [InlineData("Esc")]
    [InlineData("Left")]
    [InlineData("Backspace")]
    [InlineData("Ctrl+Alt+E")]
    public void Reserved_keys_are_refused(string text) => Assert.NotNull(ShortcutMap.GetReservedReason(G(text)));

    [Theory]
    [InlineData("F2")]
    [InlineData("Delete")]
    [InlineData("Shift+Delete")]
    [InlineData("Ctrl+Shift+K")]
    [InlineData("Alt+P")]
    [InlineData("Ctrl+Alt+F9")]
    public void Ordinary_keys_are_allowed(string text) => Assert.Null(ShortcutMap.GetReservedReason(G(text)));

    [Fact]
    public void Built_in_set_has_no_conflicts_and_no_reserved_keys()
    {
        var map = new ShortcutMap(ShortcutDefaults.All);
        Assert.Empty(map.FindConflicts());
        Assert.All(ShortcutDefaults.All.SelectMany(d => d.Gestures), g => Assert.Null(ShortcutMap.GetReservedReason(g)));
        Assert.Equal(ShortcutDefaults.All.Count, ShortcutDefaults.All.Select(d => d.Id).Distinct().Count());
    }

    [Fact]
    public void Built_in_set_covers_the_explorer_keys()
    {
        var map = new ShortcutMap(ShortcutDefaults.All);
        foreach (var (id, key) in new[]
        {
            ("edit.copy", "Ctrl+C"), ("edit.cut", "Ctrl+X"), ("edit.paste", "Ctrl+V"), ("edit.selectall", "Ctrl+A"),
            ("window.new", "Ctrl+N"), ("tab.new", "Ctrl+T"), ("tab.close", "Ctrl+W"), ("file.rename", "F2"),
            ("nav.refresh", "F5"), ("nav.back", "Alt+Left"), ("nav.forward", "Alt+Right"), ("nav.up", "Alt+Up"),
            ("file.delete", "Delete"), ("file.deletepermanent", "Shift+Delete"), ("search.focus", "Ctrl+K"),
            ("palette.open", "Ctrl+Shift+P"), ("history.undo", "Ctrl+Z"),
        })
        {
            Assert.Contains(G(key), map.Find(id)!.Gestures);
        }

        // Delete must never fire outside a file list.
        Assert.Equal(ShortcutScope.FileList, map.Find("file.delete")!.Scope);
        Assert.Equal(ShortcutScope.FileList, map.Find("file.deletepermanent")!.Scope);
    }

    [Fact]
    public void Assign_moves_a_key_and_the_change_survives_a_reload()
    {
        var map = new ShortcutMap(ShortcutDefaults.All);
        Assert.Null(map.Assign("history.open", G("Ctrl+H")));

        Assert.Contains(G("Ctrl+H"), map.Find("history.open")!.Gestures);
        Assert.DoesNotContain(G("Ctrl+H"), map.Find("view.hidden")!.Gestures);
        Assert.Empty(map.FindConflicts());

        var saved = map.ExportOverrides();
        var reloaded = new ShortcutMap(ShortcutDefaults.All, saved);
        Assert.Empty(reloaded.LoadProblems);
        Assert.Equal(map.Find("history.open")!.Gestures, reloaded.Find("history.open")!.Gestures);
        Assert.Empty(reloaded.Find("view.hidden")!.Gestures);
        Assert.True(reloaded.IsCustomized("view.hidden"));
    }

    [Fact]
    public void Assign_refuses_reserved_keys_and_changes_nothing()
    {
        var map = new ShortcutMap(ShortcutDefaults.All);
        Assert.NotNull(map.Assign("tab.new", G("Alt+F4")));
        Assert.False(map.IsCustomized("tab.new"));
    }

    [Fact]
    public void Command_center_cannot_lose_its_last_key()
    {
        var map = new ShortcutMap(ShortcutDefaults.All);
        Assert.NotNull(map.Remove("palette.open", G("Ctrl+Shift+P")));
        Assert.NotNull(map.Assign("tab.new", G("Ctrl+Shift+P")));
        Assert.Contains(G("Ctrl+Shift+P"), map.Find("palette.open")!.Gestures);

        // Once it has a second key, the first can move.
        Assert.Null(map.Assign("palette.open", G("Ctrl+Shift+K")));
        Assert.Null(map.Assign("tab.new", G("Ctrl+Shift+P")));
        Assert.Equal(new[] { G("Ctrl+Shift+K") }, map.Find("palette.open")!.Gestures);
    }

    [Fact]
    public void Removing_and_resetting()
    {
        var map = new ShortcutMap(ShortcutDefaults.All);
        Assert.Null(map.Remove("search.focus", G("Ctrl+E")));
        Assert.Equal(new[] { G("Ctrl+K"), G("Ctrl+F") }, map.Find("search.focus")!.Gestures);
        Assert.True(map.IsCustomized("search.focus"));

        map.Reset("search.focus");
        Assert.False(map.IsCustomized("search.focus"));
        Assert.Equal(3, map.Find("search.focus")!.Gestures.Count);

        // Setting the defaults back by hand is not an override either.
        Assert.Null(map.Remove("nav.refresh", G("Ctrl+R")));
        Assert.Null(map.Assign("nav.refresh", G("Ctrl+R")));
        Assert.False(map.IsCustomized("nav.refresh"));
    }

    [Fact]
    public void Bad_saved_entries_are_dropped_with_a_reason()
    {
        var saved = new Dictionary<string, List<string>>
        {
            ["no.such.command"] = ["Ctrl+Q"],
            ["tab.new"] = ["Alt+F4", "nonsense"],     // all bad: defaults kept
            ["nav.home"] = ["Alt+F4", "Ctrl+Shift+F9"], // one good
            ["palette.open"] = [],                       // required: default kept
            ["view.hidden"] = [],                        // turned off on purpose
        };

        var map = new ShortcutMap(ShortcutDefaults.All, saved);
        Assert.Equal(5, map.LoadProblems.Count);
        Assert.Equal(new[] { G("Ctrl+T") }, map.Find("tab.new")!.Gestures);
        Assert.Equal(new[] { G("Ctrl+Shift+F9") }, map.Find("nav.home")!.Gestures);
        Assert.Equal(new[] { G("Ctrl+Shift+P") }, map.Find("palette.open")!.Gestures);
        Assert.Empty(map.Find("view.hidden")!.Gestures);
    }

    [Fact]
    public void Hand_edited_duplicates_are_reported_as_conflicts()
    {
        var map = new ShortcutMap(ShortcutDefaults.All, new Dictionary<string, List<string>> { ["tab.new"] = ["Ctrl+B"] });
        var conflict = Assert.Single(map.FindConflicts());
        Assert.Equal(G("Ctrl+B"), conflict.Gesture);
        Assert.Equal(new[] { "tab.new", "layout.sidebar" }, new[] { conflict.FirstId, conflict.SecondId });
    }

    [Theory]
    [InlineData("Ctrl+Z", true)]
    [InlineData("Ctrl+C", true)]
    [InlineData("Delete", true)]
    [InlineData("Shift+Delete", true)]
    [InlineData("F2", false)]
    [InlineData("Ctrl+Shift+P", false)]
    [InlineData("Alt+Left", false)]
    public void Text_boxes_keep_their_editing_keys(string text, bool editing) =>
        Assert.Equal(editing, ShortcutMap.IsTextEditingGesture(G(text)));
}
