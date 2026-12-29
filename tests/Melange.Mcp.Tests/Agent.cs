using System.IO.Pipelines;
using System.Text.Json;
using Melange.Application;
using Melange.Library.Sources;
using Melange.Simulation;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Melange.Mcp.Tests;

/// <summary>A server on a temporary folder and an MCP client connected to it, as an agent has them.</summary>
internal sealed class Agent : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _server;
    private readonly bool _ownsFolder;

    private Agent(HeadlessHost host, McpClient client, Task server, bool ownsFolder, CancellationTokenSource stop)
    {
        (Host, Client, _server, _ownsFolder, _stop) = (host, client, server, ownsFolder, stop);
    }

    public HeadlessHost Host { get; }

    public McpClient Client { get; }

    public DocumentSession Session => Host.Session!;

    /// <param name="backend">The simulator; a fake one that solves the RC circuit when null.</param>
    /// <param name="folder">The project folder; a new one when null.</param>
    /// <param name="project">A project to make at once; none when null.</param>
    public static async Task<Agent> StartAsync(ISimulatorBackend? backend = null, string? folder = null, string? project = "test")
    {
        var where = folder ?? Directory.CreateTempSubdirectory("melange-mcp-").FullName;
        var host = new HeadlessHost(where, LibraryCatalog.CreateBasic(), new SimulatorRegistry([backend ?? new FakeBackend { ReadsResults = true, Results = RcSolver.Solve }]));
        var (toServer, toClient) = (new Pipe(), new Pipe());
        var stop = new CancellationTokenSource();
        var server = AgentServer.RunAsync(host, toServer.Reader.AsStream(), toClient.Writer.AsStream(), stop.Token);
        var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()), cancellationToken: TestContext.Current.CancellationToken);
        var agent = new Agent(host, client, server, folder is null, stop);
        if (project is not null)
        {
            await agent.Call("open_project", new { path = project, create = true });
        }

        return agent;
    }

    /// <summary>Calls a tool that must work and gives its answer.</summary>
    public async Task<JsonElement> Call(string tool, object? arguments = null)
    {
        var result = await Raw(tool, arguments);
        var text = Text(result);
        Assert.False(result.IsError is true, $"{tool}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    /// <summary>Calls a tool that must refuse and gives the reason.</summary>
    public async Task<string> Fails(string tool, object? arguments = null)
    {
        var result = await Raw(tool, arguments);
        Assert.True(result.IsError is true, $"{tool} worked: {Text(result)}");
        return Text(result);
    }

    public async Task<CallToolResult> Raw(string tool, object? arguments = null) =>
        await Client.CallToolAsync(tool, JsonSerializer.SerializeToElement(arguments ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value), cancellationToken: TestContext.Current.CancellationToken);

    public static string Text(CallToolResult result) => string.Join('\n', result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    /// <summary>The RC low-pass: V1 to R1, R1 to C1, with the label out, as an agent would build it.</summary>
    public async Task BuildRcAsync()
    {
        await Call("place_component", new { part = "melange-basic:voltage", x = 0, y = 0, properties = new { value = "0", ac = "1" } });
        await Call("place_component", new { part = "melange-basic:resistor", x = 192, y = 0, orientation = "R270", properties = new { value = "1k" } });
        await Call("place_component", new { part = "melange-basic:capacitor", x = 384, y = 0, properties = new { value = "1u" } });
        await Call("place_component", new { part = "melange-basic:ground", x = 0, y = 128 });
        await Call("connect_pins", new { pins = new[] { "V1.+", "R1.1" } });
        await Call("connect_pins", new { pins = new[] { "R1.2", "C1.1" } });
        await Call("connect_pins", new { pins = new[] { "V1.-", "GND1.0", "C1.2" } });
        await Call("add_net_label", new { pin = "C1.1", name = "out" });
        await Call("upsert_profile", new { name = "Bode", analysis = ".ac dec 50 1 100Meg" });
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await _stop.CancelAsync();
        try
        {
            await _server;
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }

        var folder = Host.Folder;
        Host.Dispose();
        _stop.Dispose();
        if (_ownsFolder)
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
