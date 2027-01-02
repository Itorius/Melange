using System.Globalization;
using Melange.Analysis;
using Melange.Application;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Simulation;

namespace Melange.Mcp;

/// <summary>What the tools share: the open project, and finding things in it by the names an agent uses.</summary>
internal sealed class ToolContext(IAgentHost host)
{
    /// <summary>Starts the undo label of every change an agent makes, so the user can tell them from their own.</summary>
    public const string LabelPrefix = "Agent: ";

    public IAgentHost Host { get; } = host;

    public RunTracker Runs { get; } = new(host);

    public DocumentSession Session => Host.Session ?? throw new ToolException("No project is open. Call open_project first.");

    public string Folder => Session.Folder ?? throw new ToolException("The project was never saved, so it has no folder. The user has to save it first.");

    /// <summary>The backend the project prefers, or the first; its dialect is used for netlists.</summary>
    public ISimulatorBackend Backend(string? id = null)
    {
        var simulators = Host.Simulators;
        if (id is not null)
        {
            return simulators.Find(id) ?? throw new ToolException($"There is no simulator '{id}'. There is: {string.Join(", ", simulators.All.Select(b => b.Id))}.");
        }

        return (Host.Session?.Project.PreferredSimulator is { } preferred ? simulators.Find(preferred) : null)
            ?? simulators.All.FirstOrDefault()
            ?? throw new ToolException("This server has no simulators.");
    }

    public SimulationProfile Profile(string? name)
    {
        var session = Session;
        if (name is not null)
        {
            return session.FindProfile(name) ?? throw new ToolException($"There is no profile '{name}'. {ProfileNames(session)}");
        }

        return session.Profiles.Count == 1 ? session.Profiles[0] : throw new ToolException($"Say which profile. {ProfileNames(session)}");
    }

    private static string ProfileNames(DocumentSession session) => session.Profiles.Count == 0
        ? "The project has none; make one with upsert_profile."
        : $"The project has: {string.Join(", ", session.Profiles.Select(p => p.Name))}.";

    /// <summary>
    /// Makes a change as one undo step on the thread that edits. <paramref name="change"/> plans it on the current schematic
    /// and gives its label, the edit and what to answer once it is made.
    /// </summary>
    public Task<string> EditAsync(Func<CircuitView, (string Label, ProjectEdit Edit, Func<CircuitView, object> Answer)> change) => Host.InvokeAsync(() =>
    {
        var session = Session;
        if (session.Project.IsReadOnly)
        {
            throw new ToolException("The project was made by a newer version of Melange and cannot be changed.");
        }

        var (label, edit, answer) = change(View());
        session.Execute(new LabelledEdit(LabelPrefix + label, edit));
        return AgentJson.Write(answer(View()));
    });

    public CircuitView View() => new(Session.Schematic, Host.Library);

    /// <summary>Text that ends up in a netlist must not start a line of its own there.</summary>
    public static string OneLine(string? text, string what)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
        {
            throw new ToolException($"{what} must be text on one line.");
        }

        return text.Trim();
    }
}

/// <summary>A pin of a placed part.</summary>
internal sealed record PlacedPin(Sheet Sheet, ComponentInstance Part, int Index, string Name, GridPoint At)
{
    /// <summary>For a pin that is a bus, which of its nets this is. All its nets are pins of their own, at one place.</summary>
    public BusBit? Bus { get; init; }

    /// <summary>How the tools write it, such as <c>R1.2</c>.</summary>
    public override string ToString() => $"{Part.Designator}.{Name}";
}

/// <summary>One snapshot of the schematic with its parts looked up and its nets worked out.</summary>
internal sealed class CircuitView
{
    private ConnectivityResult? _connectivity;

    public CircuitView(SchematicDocument document, ISymbolCatalog library)
    {
        Document = document;
        Catalog = BlockCatalog.For(library, document);
        Pins = new CatalogPinResolver(Catalog);
    }

    public SchematicDocument Document { get; }

    public BlockCatalog Catalog { get; }

    public CatalogPinResolver Pins { get; }

    public ConnectivityResult Connectivity => _connectivity ??= new NetExtractor(Pins).Extract(Document);

    /// <summary>The sheet with a name or id; the only one when none is given.</summary>
    public Sheet Sheet(string? nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId))
        {
            return Document.Sheets.Count == 1 ? Document.Sheets[0] : throw new ToolException($"Say which sheet: {SheetNames()}.");
        }

        return Document.Sheets.Find(s => string.Equals(s.Name, nameOrId, StringComparison.OrdinalIgnoreCase))
            ?? (ObjectId.TryParse(nameOrId, out var id) ? Document.FindSheet(id) : null)
            ?? throw new ToolException($"There is no sheet '{nameOrId}'. The project has: {SheetNames()}.");
    }

    private string SheetNames() => string.Join(", ", Document.Sheets.Select(s => s.Name));

    /// <summary>The part with a designator or id, on one sheet or on all of them.</summary>
    public (Sheet Sheet, ComponentInstance Part) Part(string name, string? sheet = null) =>
        FindPart(name, sheet) ?? throw new ToolException($"There is no part '{name}'{(sheet is null ? "" : $" on {sheet}")}. get_sheet lists the parts.");

    private (Sheet Sheet, ComponentInstance Part)? FindPart(string name, string? sheet)
    {
        var sheets = string.IsNullOrWhiteSpace(sheet) ? Document.Sheets : [Sheet(sheet)];
        if (ObjectId.TryParse(name, out var id) && sheets.Find(s => s.Objects.ContainsKey(id)) is { } on && on.Find(id) is ComponentInstance byId)
        {
            return (on, byId);
        }

        var found = sheets.SelectMany(s => s.Components.Where(c => string.Equals(c.Designator, name, StringComparison.OrdinalIgnoreCase)).Select(c => (s, c))).ToList();
        return found.Count switch
        {
            0 => null,
            1 => found[0],
            _ => throw new ToolException($"There are {found.Count} parts named {name}, on {string.Join(" and ", found.Select(f => f.s.Name))}. Say which sheet, or use the id."),
        };
    }

    /// <summary>A pin written as <c>R1.2</c> or <c>U1.out</c>: by its name, else by its number in SPICE order from 1.</summary>
    public PlacedPin Pin(string text, string? sheet = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        // A designator may have dots of its own, so every dot is tried, the last one first.
        for (var dot = text.LastIndexOf('.'); dot > 0; dot = text.LastIndexOf('.', dot - 1))
        {
            if (FindPart(text[..dot], sheet) is not var (on, part))
            {
                continue;
            }

            var name = text[(dot + 1)..];
            var pins = PinsOf(on, part);
            return pins.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? pins.FirstOrDefault(p => p.Bus is { Place: 0 } bus && string.Equals(bus.Name.ToString(), name, StringComparison.OrdinalIgnoreCase))
                ?? (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? pins.ElementAtOrDefault(number - 1) : null)
                ?? throw new ToolException(pins.Count == 0
                    ? $"The part {part.Definition} of {part.Designator} is in no library here, so its pins are not known."
                    : $"{part.Designator} has no pin '{name}'. Its pins are: {string.Join(", ", pins.Where(p => p.Bus is null or { Place: 0 }).Select(p => $"{part.Designator}.{p.Bus?.Name.ToString() ?? p.Name}"))}.");
        }

        throw new ToolException(text.Contains('.', StringComparison.Ordinal)
            ? $"There is no part for the pin '{text}'. get_sheet lists the parts and their pins."
            : $"'{text}' is not a pin. Write the part and the pin with a dot between them, such as R1.2 or U1.out.");
    }

    public IReadOnlyList<PlacedPin> PinsOf(Sheet sheet, ComponentInstance part) =>
        Pins.Resolve(part) is { } resolved
            ? [.. resolved.Pins.Select((p, i) => new PlacedPin(sheet, part, i, p.Name, part.Position + part.Orientation.Apply(p.Offset)) { Bus = p.Bus })]
            : [];

    public Net? NetOf(PlacedPin pin) => Connectivity.NetOf(pin.Part.Id, pin.Index);

    /// <summary>The pin and, when it is a bus, those of its other nets, in the order of the bus.</summary>
    public IReadOnlyList<PlacedPin> WholePin(PlacedPin pin) =>
        pin.Bus is { } bus ? [.. PinsOf(pin.Sheet, pin.Part).Where(p => p.At == pin.At && p.Bus?.Name == bus.Name)] : [pin];

    /// <summary>The pins of a net as the tools write them.</summary>
    public IReadOnlyList<string> PinNames(Net net) =>
    [
        .. net.Pins.Select(p => Document.FindSheetOf(p.Component) is { } sheet && sheet.Find(p.Component) is ComponentInstance part && PinsOf(sheet, part).ElementAtOrDefault(p.Index) is { } pin && !IsGround(part) ? pin.ToString() : null)
            .OfType<string>()
            .Order(StringComparer.OrdinalIgnoreCase),
    ];

    public bool IsGround(ComponentInstance part) => Catalog.Find(part.Definition.ToString())?.Kind == ComponentKind.Ground;

    /// <summary>The area a part covers; null when it has no symbol.</summary>
    public GridRect? BodyOf(ComponentInstance part) => Catalog.FindSymbol(part.Definition.ToString())?.BoundsAt(part.Position, part.Orientation);

    /// <summary>A part with its values, and its pins with where they are and the net each is on.</summary>
    public PartView Describe(Sheet sheet, ComponentInstance part) => new(
        part.Designator,
        part.Id.ToString(),
        part.Definition.SheetId is { } block && Document.FindSheet(block) is { } blockSheet ? $"block of sheet {blockSheet.Name}" : part.Definition.ToString(),
        part.Position.X,
        part.Position.Y,
        part.Orientation.ToString(),
        part.Properties.Count == 0 ? null : part.Properties.ToDictionary(p => p.Key, p => p.Value),
        [.. PinsOf(sheet, part).Where(p => p.Bus is null or { Place: 0 }).Select(p => p.Bus is { } bus
            ? new PinView(bus.Name.ToString(), p.At.X, p.At.Y, null) { Nets = [.. WholePin(p).Select(b => NetOf(b)?.Name ?? "")] }
            : new PinView(p.Name, p.At.X, p.At.Y, NetOf(p)?.Name))]);
}

internal sealed record PartView(string Name, string Id, string Part, int X, int Y, string Orientation, IReadOnlyDictionary<string, string>? Properties, IReadOnlyList<PinView> Pins);

internal sealed record PinView(string Name, int X, int Y, string? Net)
{
    /// <summary>The nets of a pin that is a bus, in its order.</summary>
    public IReadOnlyList<string>? Nets { get; init; }
}
