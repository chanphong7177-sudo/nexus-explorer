namespace NexusExplorer.Services.Commands;

/// <summary>Display order of command categories in the Command Center.</summary>
public static class CommandCategories
{
    public const string Navigation = "Navigation";
    public const string Files = "Files";
    public const string Selection = "Selection";
    public const string View = "View";
    public const string Tabs = "Tabs";
    public const string Search = "Search";
    public const string Tools = "Tools";
    public const string Transfers = "Transfers";
    public const string History = "History";
    public const string App = "App";

    /// <summary>Categories in the order the Command Center lists them when nothing is typed.</summary>
    public static readonly IReadOnlyList<string> Order =
        [Navigation, Files, Selection, View, Tabs, Search, Tools, Transfers, History, App];

    public static int Rank(string category)
    {
        for (var i = 0; i < Order.Count; i++)
        {
            if (string.Equals(Order[i], category, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return Order.Count;
    }
}

/// <summary>
/// One action of the application, reachable from the Command Center and (when it has a gesture)
/// from the keyboard. A command never contains its own copy of the logic: <see cref="Execute"/>
/// calls the same view-model method that the toolbar, menus and shortcuts use, so safety checks
/// (Recycle Bin by default, confirmation before permanent deletes) are shared.
/// </summary>
public sealed class AppCommand
{
    /// <summary>Stable identifier, also used by keyboard shortcuts and the "recently used" list ("file.delete").</summary>
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required string Category { get; init; }

    /// <summary>One line shown under the title.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>Segoe Fluent Icons glyph.</summary>
    public string Glyph { get; init; } = "";

    /// <summary>Extra words the fuzzy search matches ("trash", "remove" for delete).</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>The command deletes or overwrites something. Shown with a warning colour; its action keeps its own confirmation.</summary>
    public bool IsDestructive { get; init; }

    /// <summary>
    /// Null when the command can run now; otherwise a short reason shown instead of running it
    /// ("Select one or more items first."). Evaluated when the Command Center opens.
    /// </summary>
    public Func<string?>? DisabledReason { get; init; }

    /// <summary>False hides the command entirely in the current context (for example pane commands with one pane).</summary>
    public Func<bool>? IsVisible { get; init; }

    /// <summary>Current state of a toggle ("On", "Off", "Dark"), shown beside the title. Null for plain actions.</summary>
    public Func<string?>? State { get; init; }

    /// <summary>Runs the action. Called on the UI thread.</summary>
    public required Func<Task> Execute { get; init; }

    /// <summary>False keeps the command out of the Command Center (shortcut-only commands such as "next tab").</summary>
    public bool ShowInPalette { get; init; } = true;

    public string? GetDisabledReason()
    {
        try
        {
            return DisabledReason?.Invoke();
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public string? GetState()
    {
        try
        {
            return State?.Invoke();
        }
        catch
        {
            return null;
        }
    }

    public bool GetIsVisible()
    {
        try
        {
            return IsVisible?.Invoke() ?? true;
        }
        catch
        {
            return false;
        }
    }

    public static AppCommand Create(string id, string title, string category, string glyph, Action execute, string description = "", params string[] keywords) =>
        new()
        {
            Id = id,
            Title = title,
            Category = category,
            Glyph = glyph,
            Description = description,
            Keywords = keywords,
            Execute = () =>
            {
                execute();
                return Task.CompletedTask;
            },
        };

    public override string ToString() => $"{Category}: {Title} ({Id})";
}
