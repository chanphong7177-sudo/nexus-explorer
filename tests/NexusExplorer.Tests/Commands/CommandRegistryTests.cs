namespace NexusExplorer.Tests.Commands;

public sealed class CommandRegistryTests
{
    private sealed class MemoryUsage : ICommandUsageStore
    {
        public List<string> Saved { get; private set; } = [];
        public IReadOnlyList<string> Load() => Saved;
        public void Save(IReadOnlyList<string> ids) => Saved = [.. ids];
    }

    private static CommandRegistry Create(out MemoryUsage usage)
    {
        usage = new MemoryUsage();
        return new CommandRegistry(usage, new TestLogger());
    }

    private static AppCommand Command(string id, string title, string category, Func<Task>? run = null, Func<string?>? disabled = null, params string[] keywords) => new()
    {
        Id = id,
        Title = title,
        Category = category,
        Keywords = keywords,
        DisabledReason = disabled,
        Execute = run ?? (() => Task.CompletedTask),
    };

    [Fact]
    public void Fuzzy_search_ranks_title_matches_first()
    {
        var registry = Create(out _);
        registry.Register(Command("file.newfolder", "New folder", CommandCategories.Files));
        registry.Register(Command("nav.forward", "Go forward", CommandCategories.Navigation));
        registry.Register(Command("file.rename", "Rename", CommandCategories.Files));

        Assert.Equal("file.newfolder", registry.Search("nf")[0].Command.Id);
        Assert.Equal("file.rename", registry.Search("renam")[0].Command.Id);
        Assert.Empty(registry.Search("zzzz"));
    }

    [Fact]
    public void Keywords_find_commands_by_other_words()
    {
        var registry = Create(out _);
        registry.Register(Command("file.delete", "Delete", CommandCategories.Files, keywords: ["trash", "remove"]));
        Assert.Equal("file.delete", Assert.Single(registry.Search("trash")).Command.Id);
    }

    [Fact]
    public async Task Disabled_commands_do_not_run_and_say_why()
    {
        var registry = Create(out _);
        var ran = false;
        registry.Register(Command("file.delete", "Delete", CommandCategories.Files, () => { ran = true; return Task.CompletedTask; }, () => "Select something first."));

        var match = Assert.Single(registry.Search("delete"));
        Assert.False(match.IsEnabled);
        Assert.Equal("Select something first.", match.DisabledReason);
        Assert.Equal(CommandRunResult.Disabled, await registry.ExecuteAsync("file.delete"));
        Assert.False(ran);
    }

    [Fact]
    public async Task Running_a_command_records_it_as_recent()
    {
        var registry = Create(out var usage);
        registry.Register(Command("a.one", "One", CommandCategories.App));
        registry.Register(Command("a.two", "Two", CommandCategories.App));

        Assert.Equal(CommandRunResult.Ran, await registry.ExecuteAsync("a.two"));
        Assert.Equal(["a.two"], usage.Saved);
        var first = registry.Search(string.Empty)[0];
        Assert.Equal("a.two", first.Command.Id);
        Assert.True(first.IsRecent);
        Assert.Equal(CommandRunResult.NotFound, await registry.ExecuteAsync("missing"));
    }

    [Fact]
    public async Task Shortcut_runs_do_not_change_recent_list()
    {
        var registry = Create(out var usage);
        registry.Register(Command("a.one", "One", CommandCategories.App));
        await registry.ExecuteAsync("a.one", recordUse: false);
        Assert.Empty(usage.Saved);
    }

    [Fact]
    public async Task A_failing_command_is_reported_not_thrown()
    {
        var registry = Create(out _);
        Exception? reported = null;
        registry.Failed += (_, e) => reported = e.Error;
        registry.Register(Command("boom", "Boom", CommandCategories.App, () => throw new InvalidOperationException("nope")));
        Assert.Equal(CommandRunResult.Failed, await registry.ExecuteAsync("boom"));
        Assert.NotNull(reported);
    }
}
