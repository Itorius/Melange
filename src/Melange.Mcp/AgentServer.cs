using System.Reflection;
using Melange.Mcp.Tools;
using Melange.Results;
using Melange.Schematic;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Melange.Mcp;

/// <summary>
/// Melange's MCP server (docs/architecture/10-automation-mcp.md): the tools with which an AI agent reads and changes a project,
/// runs it and reads the results. Installing simulators is not among them; that stays with the user.
/// </summary>
public static class AgentServer
{
    private const string Instructions = """
        Melange is a schematic editor and front end for circuit simulators such as LTspice.
        A usual session: get_project (or open_project), place_component for each part, connect_pins, add_net_label for the nets of interest, run_erc, upsert_profile, run_simulation, then measure, get_vector_stats, sample_vectors or render_plot.
        Parts are addressed by name (R1), pins as part and pin (R1.2, V1.+), nets by name (out). Every circuit needs a ground part (melange-basic:ground).
        In part values M and Meg are both mega and m is milli. In SPICE text (profiles, add_directive, set_model) M is milli, as in SPICE.
        Every change is one step the user can undo. Changes are only written to disk by save_project.
        """;

    /// <summary>Serves one client over a pair of streams, such as standard input and output, until it leaves.</summary>
    public static async Task RunAsync(IAgentHost host, Stream input, Stream output, CancellationToken cancellationToken = default)
    {
        await using var transport = new StreamServerTransport(input, output, "melange");
        await using var server = McpServer.Create(transport, Options(host));
        await server.RunAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The server's name, tools and resources for a project.</summary>
    public static McpServerOptions Options(IAgentHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var context = new ToolContext(host);
        var (project, schematic, simulation) = (new ProjectTools(context), new SchematicTools(context), new SimulationTools(context));
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "melange", Title = "Melange", Version = typeof(AgentServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0" },
            ServerInstructions = Instructions,
            ToolCollection = [],
            ResourceCollection = [],
        };
        foreach (var tools in new object[] { project, schematic, new EditTools(context), new ProfileTools(context), simulation, new ResultTools(context), new PictureTools(context) })
        {
            foreach (var method in Methods<McpServerToolAttribute>(tools))
            {
                options.ToolCollection.Add(new ExplainingTool(McpServerTool.Create(method, tools)));
            }
        }

        var resources = new ProjectResources(project, schematic, simulation);
        foreach (var method in Methods<McpServerResourceAttribute>(resources))
        {
            options.ResourceCollection.Add(McpServerResource.Create(method, resources));
        }

        return options;
    }

    private static IEnumerable<MethodInfo> Methods<T>(object target)
        where T : Attribute =>
        target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.GetCustomAttribute<T>() is not null);

    /// <summary>Tells the agent why a call failed, so it can do better. The SDK alone would only say that it did.</summary>
    private sealed class ExplainingTool(McpServerTool inner) : McpServerTool
    {
        public override Tool ProtocolTool => inner.ProtocolTool;

        public override IReadOnlyList<object> Metadata => inner.Metadata;

        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            try
            {
                return await inner.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is ToolException or EditException or RawFormatException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException or System.Text.Json.JsonException)
            {
                return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = e.Message }] };
            }
        }
    }
}
