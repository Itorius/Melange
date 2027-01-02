using System.ComponentModel;
using Melange.Application.Models;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using ModelContextProtocol.Server;

namespace Melange.Mcp.Tools;

/// <summary>Reading the schematic, and the parts there are.</summary>
internal sealed class SchematicTools(ToolContext context)
{
    private const int MaxParts = 50;

    /// <summary>Clients give up on a call that takes much longer.</summary>
    private static readonly TimeSpan LongestScan = TimeSpan.FromSeconds(20);

    [McpServerTool(Name = "get_sheet", Title = "Get sheet", ReadOnly = true, OpenWorld = false)]
    [Description("What is on a sheet: parts with their values, positions and pins (each with the net it is on), net labels, ports, taps that take nets off a bus, the sheet's parameters, couplings between inductors, SPICE directives and texts. Positions are in grid units; one grid step is 16 and y goes down.")]
    public string GetSheet(
        [Description("The sheet's name or id; not needed when the project has one sheet.")] string? sheet = null,
        [Description("Also list the wires.")] bool wires = false)
    {
        var view = context.View();
        var on = view.Sheet(sheet);
        return AgentJson.Write(new
        {
            Sheet = on.Name,
            Id = on.Id.ToString(),
            Parts = on.Components.OrderBy(c => c.Designator, StringComparer.OrdinalIgnoreCase).Select(c => view.Describe(on, c)),
            Labels = Any(on.Labels.Select(l => new { Id = l.Id.ToString(), l.Name, l.Anchor.X, l.Anchor.Y, Global = l.Scope == LabelScope.Global ? true : (bool?)null })),
            Ports = Any(on.Ports.Select(p => new { Id = p.Id.ToString(), p.Name, p.Direction, p.Anchor.X, p.Anchor.Y })),
            BusTaps = Any(on.Taps.Select(t => new { Id = t.Id.ToString(), t.Nets, Bus = new[] { t.BusEnd.X, t.BusEnd.Y }, Net = new[] { t.NetEnd.X, t.NetEnd.Y } })),
            Parameters = Any(on.Parameters.Select(p => new { p.Name, p.Value, p.Comment })),
            Couplings = Any(on.Couplings.Select(c => new { c.Name, Inductors = c.Inductors.Select(id => on.Find(id)?.Describe() ?? "deleted"), c.Coefficient })),
            Directives = Any(on.Directives.Select(d => new { Id = d.Id.ToString(), d.Text, d.Anchor.X, d.Anchor.Y })),
            Texts = Any(on.Texts.Select(t => new { Id = t.Id.ToString(), t.Text, t.Anchor.X, t.Anchor.Y })),
            Wires = wires ? on.Wires.Select(w => new { Id = w.Id.ToString(), From = new[] { w.A.X, w.A.Y }, To = new[] { w.B.X, w.B.Y } }) : null,
        });
    }

    [McpServerTool(Name = "get_connectivity", Title = "Get connectivity", ReadOnly = true, OpenWorld = false)]
    [Description("The nets of the whole project with the pins on each. Net names are the ones simulation results use, such as V(out).")]
    public string GetConnectivity(
        [Description("Only the net with this name.")] string? net = null,
        [Description("Only the nets of this part, such as R1.")] string? part = null)
    {
        var view = context.View();
        IEnumerable<Schematic.Connectivity.Net> nets = view.Connectivity.Nets;
        if (part is not null)
        {
            nets = view.Connectivity.NetsOf(view.Part(part).Part.Id).Distinct();
        }

        if (net is not null)
        {
            nets = nets.Where(n => string.Equals(n.Name, net, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } found
                ? found
                : throw new ToolException($"There is no net '{net}'. Call get_connectivity without a net to list them.");
        }

        return AgentJson.Write(new
        {
            Nets = nets.Where(n => n.Pins.Length > 0 || !n.Objects.IsEmpty).Select(n => new
            {
                n.Name,
                Ground = n.IsGround ? true : (bool?)null,
                Pins = view.PinNames(n),
                Sheet = view.Document.Sheets.Count > 1 && n.Sheet is { } id ? view.Document.FindSheet(id)?.Name : null,
            }),
        });
    }

    [McpServerTool(Name = "run_erc", Title = "Check schematic", ReadOnly = true, OpenWorld = false)]
    [Description("Checks the schematic: unconnected pins, no ground, missing values, duplicate names, unknown parts. Each problem names the parts it is about.")]
    public string RunErc()
    {
        var view = context.View();
        var problems = DesignChecks.Run(view.Document, context.Host.Library, r => view.Catalog.FindSymbol(r) is not null).Diagnostics;
        return AgentJson.Write(new { Ok = !problems.Any(p => p.IsError), Problems = ProblemView.Of(RunTracker.Ordered(problems), view.Document) });
    }

    [McpServerTool(Name = "search_library", Title = "Search library", ReadOnly = true, OpenWorld = false)]
    [Description("Finds parts to place: the built-in ones (melange-basic: resistor, capacitor, inductor, voltage, current, rfport, ground, diode, npn, pnp, nmos, pmos, and the function blocks gain, sum, sum3, multiplier, divider, limiter, integrator, differentiator, transfer, table, hysteresis, slewrate, and the logic parts inverter, buffer, and, or, nand, nor, xor, schmitt, dflipflop, srflipflop, adc, dac), those of the installed simulator and imported models. Gives each part's reference, pins and parameters.")]
    public async Task<string> SearchLibrary(
        [Description("Words in the name, description or category, such as 'opamp' or 'LT1001'.")] string query,
        [Description("The most parts to give, up to 50.")] int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var library = context.Host.Library;
        _ = library.ScanAsync(CancellationToken.None);
        var isComplete = true;
        try
        {
            await library.WhenScannedAsync().WaitAsync(LongestScan, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            isComplete = false;
        }

        // The project's own copies of parts count, also of those this computer's libraries do not have.
        var project = context.Host.Session?.Schematic ?? SchematicDocument.Empty;
        var catalog = BlockCatalog.For(library, project);
        var found = library.Search(query, [.. ProjectParts.List(project)]);
        return AgentJson.Write(new
        {
            Found = found.Count,
            Note = isComplete ? null : "Melange is still reading the simulator's parts for the first time, so some may be missing. Search again in half a minute.",
            Parts = found.Take(Math.Clamp(limit, 1, MaxParts)).Select(p => catalog.Find(p.Reference) is { } part
                ? (object)new
                {
                    Part = p.Reference,
                    Description = p.Description.Length > 0 ? p.Description : null,
                    Pins = part.Pins.Where(pin => pin.Bus is null or { Place: 0 }).Select(pin => pin.Bus?.Name.ToString() ?? pin.Name),
                    Parameters = Any(part.Parameters.Select(DescribeParameter)),
                }
                : new { Part = p.Reference, Problem = "Its definition could not be read, so it cannot be placed." }),
        });
    }

    internal static object DescribeParameter(ParameterDefinition parameter) => new
    {
        parameter.Name,
        Description = parameter.Description.Length > 0 ? parameter.Description : null,
        Unit = parameter.Unit?.Symbol,
        Required = parameter.Required ? true : (bool?)null,
        Default = parameter.Default ?? parameter.Inherited,
    };

    /// <summary>The items, or null (which is left out) when there are none.</summary>
    internal static IReadOnlyList<T>? Any<T>(IEnumerable<T> items) => items.ToList() is { Count: > 0 } list ? list : null;
}
