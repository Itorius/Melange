using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Settings;
using Melange.Mcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Melange.App.Tests;

/// <summary>An AI agent in the open window: a real MCP client over HTTP.</summary>
public sealed class AgentTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static MainWindow Window(FakeBackend backend, SettingsService? settings = null)
    {
        var window = new MainWindow { Width = 1200, Height = 760 };
        var simulators = new SimulatorRegistry([backend]);
        window.DataContext = new MainWindowViewModel(simulators, new StorageFileDialogs(window));
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.UseAgents(simulators, settings, port: 0);
        window.Show();
        return window;
    }

    private static Task<McpClient> ConnectAsync(MainWindow window)
    {
        // As a client reads it from its configuration.
        var server = JsonDocument.Parse(window.Agents!.Configuration!).RootElement.GetProperty("mcpServers").GetProperty("melange");
        return McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(server.GetProperty("url").GetString()!),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = server.GetProperty("headers").GetProperty("Authorization").GetString()! },
            }),
            new McpClientOptions { ClientInfo = new Implementation { Name = "test", Title = "Test agent", Version = "1" } },
            cancellationToken: TestContext.Current.CancellationToken);
    }

    private static async Task<(string Text, bool Failed)> Call(McpClient client, string tool, object? arguments = null)
    {
        var result = await client.CallToolAsync(
            tool,
            JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value),
            cancellationToken: TestContext.Current.CancellationToken);
        return (string.Join('\n', result.Content.OfType<TextContentBlock>().Select(c => c.Text)), result.IsError is true);
    }

    [Fact]
    public Task An_agents_edits_and_runs_show_in_the_window_and_can_be_undone() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend { ReadsResults = true };
        var window = Window(backend);
        var (saved, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(saved.Path!));
        window.Agents!.IsOn = true;
        await using var client = await ConnectAsync(window);
        var before = window.Editor.Session.Project;

        var (text, failed) = await Call(client, "set_property", new { part = "R1", name = "value", value = "2k" });
        window.Settle();

        Assert.False(failed, text);
        Assert.Equal("2k", window.Editor.Sheet!.Components.Single(c => c.Designator == "R1").Properties["value"]);
        Assert.Equal("Agent: set R1 value", window.Editor.Session.UndoLabel);
        Assert.Equal("Test agent is working here", window.Agents.Status);
        Assert.True(window.Named<Button>("StatusAgents").IsEffectivelyVisible);

        (text, failed) = await Call(client, "run_simulation", new { profile = window.Editor.Session.Profiles[0].Name });
        window.Settle();

        Assert.False(failed, text);
        Assert.Contains("\"succeeded\"", text, StringComparison.Ordinal);
        Assert.Contains("V(out)", text, StringComparison.Ordinal);
        Assert.Equal(window.Editor.Session.Profiles[0].Name, window.Results.Current?.Profile);
        Screenshots.Save(window.CaptureRenderedFrame()!, "agent-at-work");

        window.Commands.Execute(AppCommands.Undo);
        Assert.Equal(before.Schematic, window.Editor.Session.Schematic);
    });

    [Fact]
    public Task Only_the_user_opens_projects() => Headless.RunAsync(async () =>
    {
        var window = Window(new FakeBackend());
        window.Agents!.IsOn = true;
        await using var client = await ConnectAsync(window);

        // Untitled: it can be drawn in, but not run or saved.
        Assert.False((await Call(client, "place_component", new { part = "melange-basic:resistor" })).Failed);
        Assert.True((await Call(client, "save_project")).Failed);

        var (saved, _) = RcProject.Create(_folder);
        window.ConfirmUnsaved = _ => Task.FromResult(UnsavedChoice.Discard);
        Assert.Null(await window.OpenProjectAsync(saved.Path!));
        Assert.True((await Call(client, "open_project", new { path = "other", create = true })).Failed);
        Assert.False((await Call(client, "open_project", new { path = Path.GetFileName(saved.Path!) })).Failed);

        await Call(client, "set_property", new { part = "R1", name = "value", value = "3k" });
        Assert.True(window.Editor.IsDirty);
        Assert.False((await Call(client, "save_project")).Failed);
        Assert.False(window.Editor.IsDirty);
    });

    [Fact]
    public Task A_picture_and_a_second_run_do_not_disturb_the_window() => Headless.RunAsync(async () =>
    {
        var window = Window(new FakeBackend { Hang = true });
        var (saved, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(saved.Path!));
        window.Agents!.IsOn = true;
        await using var client = await ConnectAsync(window);

        window.Commands.Execute(AppCommands.Run);
        var (text, failed) = await Call(client, "run_simulation", new { profile = window.Editor.Session.Profiles[0].Name });
        Assert.True(failed, text);
        Assert.Contains("running", text, StringComparison.Ordinal);
        Assert.False((await Call(client, "cancel_run")).Failed);
        await window.Run.LastRun!;
        Assert.False(window.Run.IsRunning);

        var picture = await client.CallToolAsync("render_sheet", cancellationToken: TestContext.Current.CancellationToken);
        Assert.IsType<ImageContentBlock>(Assert.Single(picture.Content));
    });

    [Fact]
    public Task The_key_stays_until_the_user_makes_a_new_one() => Headless.RunAsync(async () =>
    {
        var file = Path.Combine(_folder, "settings.json");
        var window = Window(new FakeBackend());
        var host = new WindowAgentHost(window, new SimulatorRegistry([]));

        // Stands in for the encryption of Windows.
        AgentsViewModel Start(bool canEncrypt = true) => new(
            key => HttpAgentServer.Start(host, 0, key),
            new SettingsService(new SettingsStore(file)),
            protect: key => canEncrypt ? new string([.. key.Reverse()]) : null,
            unprotect: kept => kept is null ? null : new string([.. kept.Reverse()]));

        string Key(AgentsViewModel agents) => agents.Command!.Split("Bearer ")[1].TrimEnd('"');

        string first, second;
        await using (var agents = Start())
        {
            agents.IsOn = true;
            first = Key(agents);
            Assert.DoesNotContain(first, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), StringComparison.Ordinal);
            Assert.Contains("stay the same", agents.Hint, StringComparison.Ordinal);
        }

        await using (var agents = Start())
        {
            Assert.Equal(first, Key(agents));
            agents.NewKeyCommand.Execute(null);
            second = Key(agents);
            Assert.NotEqual(first, second);
        }

        await using (var agents = Start(canEncrypt: false))
        {
            Assert.Equal(second, Key(agents));
            agents.NewKeyCommand.Execute(null);
            Assert.Contains("new each time", agents.Hint, StringComparison.Ordinal);
            Assert.Null(new SettingsStore(file).Load().Settings.AgentKey);
        }
    });

    [Fact]
    public Task Agents_are_off_until_the_user_lets_them_in_and_the_choice_is_kept() => Headless.RunAsync(async () =>
    {
        var file = Path.Combine(_folder, "settings.json");
        var window = Window(new FakeBackend(), new SettingsService(new SettingsStore(file)));
        var agents = window.Agents!;
        Assert.False(agents.IsServing);
        Assert.Null(agents.Command);
        Assert.False(window.Named<Button>("StatusAgents").IsVisible);

        Assert.True(window.Commands.Execute(AppCommands.AgentSettings));
        window.Settle();
        window.Named<CheckBox>("ServesAgentsBox").IsChecked = true;
        window.Settle();
        Assert.True(agents.IsServing);
        Assert.Equal("Agents can connect", agents.Status);
        string? copied = null;
        agents.Copy = text =>
        {
            copied = text;
            return Task.CompletedTask;
        };
        window.Named<Button>("CopyAgentCommand").Command!.Execute(null);
        Assert.StartsWith($"claude mcp add --transport http melange {agents.Address} --header \"Authorization: Bearer ", copied, StringComparison.Ordinal);
        Screenshots.Save(window.CaptureRenderedFrame()!, "settings-agents");

        await using var again = new AgentsViewModel(_ => throw new IOException("No port."), new SettingsService(new SettingsStore(file)));
        Assert.True(again.IsOn);
        Assert.False(again.IsServing);
        Assert.Equal("No port.", again.Error);

        agents.IsOn = false;
        Assert.False(agents.IsServing);
        Assert.False(new SettingsStore(file).Load().Settings.ServesAgents);
    });
}
