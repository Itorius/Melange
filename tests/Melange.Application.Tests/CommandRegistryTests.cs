using Melange.Application.Commands;

namespace Melange.Application.Tests;

public sealed class CommandRegistryTests
{
    [Theory]
    [InlineData("ctrl+shift+p", "Ctrl+Shift+P")]
    [InlineData("Shift+Ctrl+P", "Ctrl+Shift+P")]
    [InlineData("Cmd+O", "Ctrl+O")]
    [InlineData("home", "Home")]
    [InlineData("F12", "F12")]
    [InlineData("alt+meta+ctrl+x", "Ctrl+Alt+Meta+X")]
    [InlineData("Ctrl++", "Ctrl+Plus")]
    [InlineData(" Ctrl + K ", "Ctrl+K")]
    public void Shortcuts_are_normalized(string text, string expected) => Assert.Equal(expected, Shortcut.Normalize(text));

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Shift")]
    [InlineData("A+B")]
    [InlineData("Ctrl+Ctrl+A")]
    public void Malformed_shortcuts_are_rejected(string text) => Assert.Null(Shortcut.Normalize(text));

    [Theory]
    [InlineData("C", true)]
    [InlineData("Shift+C", true)]
    [InlineData("Ctrl+C", false)]
    [InlineData("Alt+F", false)]
    public void Plain_keys_are_those_that_type_text(string shortcut, bool plain) => Assert.Equal(plain, Shortcut.IsPlainKey(shortcut));

    [Fact]
    public void Defaults_reach_their_commands()
    {
        var registry = Registry();

        Assert.Equal(["Ctrl+O"], registry.ShortcutsFor("file.open"));
        Assert.Equal("file.open", registry.CommandFor("ctrl+o"));
        Assert.Equal("edit.redo", registry.CommandFor("Ctrl+Shift+Z"));
        Assert.Null(registry.CommandFor("Ctrl+P"));
        Assert.Empty(registry.Conflicts());
    }

    [Fact]
    public void A_rebound_command_has_only_its_new_shortcut()
    {
        var registry = Registry();
        var changes = 0;
        registry.Changed += (_, _) => changes++;

        var conflicts = registry.SetShortcut("edit.redo", "Ctrl+R");

        Assert.Empty(conflicts);
        Assert.Equal(["Ctrl+R"], registry.ShortcutsFor("edit.redo"));
        Assert.Null(registry.CommandFor("Ctrl+Y"));
        Assert.Equal("Ctrl+R", registry.Overrides["edit.redo"]);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Unbinding_and_resetting()
    {
        var registry = Registry();

        registry.SetShortcut("file.open", null);
        Assert.Empty(registry.ShortcutsFor("file.open"));
        Assert.Equal("", registry.Overrides["file.open"]);

        registry.ResetShortcut("file.open");
        Assert.Equal(["Ctrl+O"], registry.ShortcutsFor("file.open"));
        Assert.Empty(registry.Overrides);

        // Setting the default again is no override.
        registry.SetShortcut("view.zoomToFit", "Ctrl+H");
        registry.SetShortcut("view.zoomToFit", "home");
        Assert.Empty(registry.Overrides);
    }

    [Fact]
    public void A_shortcut_already_in_use_is_reported_as_a_conflict()
    {
        var registry = Registry();

        var conflicts = registry.SetShortcut("view.zoomToFit", "Ctrl+O");

        Assert.Equal(["file.open"], conflicts);
        var conflict = Assert.Single(registry.Conflicts());
        Assert.Equal("Ctrl+O", conflict.Shortcut);
        Assert.Equal(["file.open", "view.zoomToFit"], conflict.CommandIds);
        // The first registered command wins until the user resolves it.
        Assert.Equal("file.open", registry.CommandFor("Ctrl+O"));
    }

    [Fact]
    public void Saved_overrides_load_and_unknown_ones_are_kept_without_effect()
    {
        var registry = Registry();

        registry.LoadOverrides(new Dictionary<string, string>
        {
            ["file.open"] = "ctrl+shift+o",
            ["future.command"] = "F9",
            ["view.zoomToFit"] = "not a + valid + one",
        });

        Assert.Equal(["Ctrl+Shift+O"], registry.ShortcutsFor("file.open"));
        Assert.Equal("future.command", Assert.Single(registry.Overrides, o => o.Key == "future.command").Key);
        Assert.Equal(["Home"], registry.ShortcutsFor("view.zoomToFit"));
        Assert.Null(registry.CommandFor("F9"));
    }

    [Fact]
    public void Registration_checks_ids_and_shortcuts()
    {
        var registry = Registry();

        Assert.Throws<InvalidOperationException>(() => registry.Register(new CommandInfo("file.open", "Again", "File")));
        Assert.Throws<ArgumentException>(() => registry.Register(new CommandInfo("x.y", "Bad", "X", "shift+ctrl+a")));
        Assert.Throws<ArgumentException>(() => registry.SetShortcut("no.such", "F1"));
        Assert.Throws<ArgumentException>(() => registry.SetShortcut("file.open", "Ctrl+"));
    }

    private static CommandRegistry Registry()
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandInfo("file.open", "Open", "File", "Ctrl+O"));
        registry.Register(new CommandInfo("edit.redo", "Redo", "Edit", ["Ctrl+Y", "Ctrl+Shift+Z"]));
        registry.Register(new CommandInfo("view.zoomToFit", "Zoom to fit", "View", "Home"));
        return registry;
    }
}
