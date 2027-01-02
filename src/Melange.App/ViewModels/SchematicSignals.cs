using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Application.Optimization;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.Library.Basic;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Simulators.Ngspice;

namespace Melange.App.ViewModels;

/// <summary>What a field that names a signal or a part is for, which decides what it suggests and what can be picked for it.</summary>
public enum SignalUse
{
    /// <summary>A voltage or a current, as a measurement takes; for a noise analysis, a total or what a part adds.</summary>
    Signal,

    /// <summary>The voltage of a net, or between two.</summary>
    Voltage,

    /// <summary>What a transfer function can have as its output: a voltage, or the current of a voltage source.</summary>
    Output,

    /// <summary>A voltage or current source, by its name.</summary>
    Source,

    /// <summary>A parameter defined with <c>.param</c>.</summary>
    Parameter,

    /// <summary>A part with a number for its value, or a parameter: what the optimizer can change.</summary>
    Adjustable,

    /// <summary>A measurement of the picked profile.</summary>
    Measurement,
}

/// <summary>
/// The names of the open schematic's nets and parts as a simulator's results have them, such as <c>V(out)</c> and
/// <c>I(X1:R1)</c>. They come from the circuit itself, so they are there before the first run.
/// </summary>
public sealed partial class SchematicSignals(SchematicEditorViewModel editor)
{
    private (SchematicDocument Schematic, BlockCatalog Catalog, string Dialect)? _for;
    private SourceMap _map = SourceMap.Empty;
    private Dictionary<ObjectId, NetlistElement> _elements = [];
    private LogicNets? _logic;
    private HashSet<string> _digitalNodes = [];
    private HashSet<string> _nodesWithLogic = [];
    private IReadOnlyList<string>? _adjustable;
    private IReadOnlyList<string> _digital = [];

    private SParameters? Rf => editor.Session.ActiveProfile?.Analysis as SParameters;

    private bool IsNoise => editor.Session.ActiveProfile?.Analysis is Noise;

    /// <summary>The names a field of this kind can have, the likeliest first.</summary>
    public IReadOnlyList<string> Names(SignalUse use)
    {
        var map = Update();
        var elements = map.Elements.Values.OrderBy(e => e.Path.Blocks.Length).ThenBy(e => e.DisplayName, NaturalComparer.Instance);
        return use switch
        {
            SignalUse.Voltage => [.. Voltages(map)],
            SignalUse.Output => [.. Voltages(map), .. elements.Where(IsVoltageSource).Select(e => $"I({e.DisplayName})")],
            SignalUse.Source => [.. elements.Where(e => e.Path.IsRoot && IsSource(e)).Select(e => e.DisplayName), DcSweep.Temperature],
            SignalUse.Parameter => Parameters(),
            SignalUse.Adjustable => Adjustable(),
            SignalUse.Measurement => [.. editor.Session.ActiveProfile?.Measurements.Select(m => m.Name) ?? []],
            _ when Rf is { } rf => OfPorts(elements.Count(e => e.Path.IsRoot && IsPort(e)), rf.Noise),
            _ when IsNoise => ["V(onoise)", "V(inoise)", .. elements.Where(AddsNoise).Select(e => $"V({e.DisplayName})")],
            _ => [.. Voltages(map), .. _digital.Order(NaturalComparer.Instance).Select(d => $"D({d})"), .. elements.Select(CurrentOf).OfType<string>()],
        };
    }

    /// <summary>The name of something on the shown sheet for a field of this kind; null when it has none.</summary>
    public string? NameOf(ObjectId id, SignalUse use)
    {
        var map = Update();
        switch (editor.Sheet?.Find(id))
        {
            case Wire or NetLabel or Port or BusTap when use is SignalUse.Voltage or SignalUse.Output || (use == SignalUse.Signal && !IsNoise && Rf is null):
                return editor.Checks?.NetOf(id) is { IsGround: false } net && map.NodeOf(editor.Path, net.Key) is { } node ? $"V({node.DisplayName})" : null;
            case ComponentInstance when map.ElementOf(editor.Path, id) is { } element:
                return use switch
                {
                    SignalUse.Output => IsVoltageSource(element) ? $"I({element.DisplayName})" : null,
                    SignalUse.Source => element.Path.IsRoot && IsSource(element) ? element.DisplayName : null,
                    SignalUse.Adjustable => Adjustable().Contains(element.DisplayName, StringComparer.OrdinalIgnoreCase) ? element.DisplayName : null,
                    SignalUse.Signal when Rf is not null => null,
                    SignalUse.Signal when IsNoise => AddsNoise(element) ? $"V({element.DisplayName})" : null,
                    SignalUse.Signal => CurrentOf(element),
                    _ => null,
                };
            default:
                return null;
        }
    }

    /// <summary>
    /// What a probe shows of something on the shown sheet where digital nets and parts make a difference; null where it is an ordinary
    /// voltage or current. A net between logic parts is digital with every simulator, also with one that has a voltage for it. So is a
    /// net of a bus with a logic part on it, whatever else is there: a converter's resistors do not make a bit of a number a voltage.
    /// </summary>
    public ProbeTarget? ProbeTargetOf(ObjectId id)
    {
        switch (editor.Sheet?.Find(id))
        {
            case Wire or NetLabel or Port or BusTap when editor.Checks?.Connectivity is { } connectivity:
                // A bus is plotted as a number, in a lane like those of digital nets.
                if (connectivity.BusOf(id) is not null)
                {
                    return ProbeTarget.Digital;
                }

                return connectivity.NetAt(id) is { IsGround: false } net && Update().NodeOf(editor.Path, net.Key) is { } node
                    && (_digitalNodes.Contains(node.Node) || (_nodesWithLogic.Contains(node.Node) && IsOfBus(net.Objects)))
                    ? ProbeTarget.Digital
                    : null;

                bool IsOfBus(ImmutableArray<ObjectId> objects) => objects.Any(o => editor.Sheet.Find(o) is BusTap || connectivity.BusOf(o) is not null);
            case ComponentInstance when IsDigitalPart(id):
                return ProbeTarget.Nothing;
            default:
                return null;
        }
    }

    /// <summary>Whether a part has no current to plot because it is digital: a logic part, or a block with digital nets at all of its pins.</summary>
    public bool IsDigitalPart(ObjectId id)
    {
        if (editor.Sheet?.Find(id) is not ComponentInstance part)
        {
            return false;
        }

        // In a block that is not used anywhere, the part is not in the netlist.
        if (editor.Catalog.Find(part.Definition.ToString()) is { } definition && LogicElements.IsLogic(definition))
        {
            return true;
        }

        Update();
        return _elements.GetValueOrDefault(id) is { BlockSheet: not null, Nodes.Length: > 0 } block
            && Enumerable.Range(0, block.Nodes.Length).All(pin => _logic!.IsDigital(block, pin));
    }

    /// <summary>Whether something on the schematic can be clicked for a field of this kind.</summary>
    public bool CanPick(SignalUse use) => use is not (SignalUse.Parameter or SignalUse.Measurement) && (use != SignalUse.Signal || Rf is null);

    /// <summary>Lets the user click a wire or a part on the schematic and hands over its name.</summary>
    /// <param name="use">What the name is for.</param>
    /// <param name="picked">Gets the name; not called when the user cancels.</param>
    /// <param name="ended">Called when the picking is over either way.</param>
    /// <returns>The tool that is picking, for <see cref="Cancel"/>.</returns>
    public SchematicTool Pick(SignalUse use, Action<string> picked, Action ended)
    {
        var help = use switch
        {
            SignalUse.Source => "Click a voltage or current source to use it. Esc to cancel.",
            SignalUse.Adjustable => "Click a part whose value may change. Esc to cancel.",
            SignalUse.Voltage => "Click a wire or label to use its voltage. Esc to cancel.",
            SignalUse.Output => "Click a wire or label to use its voltage, a voltage source to use its current. Esc to cancel.",
            _ when IsNoise => "Click a part to use the noise it adds. Esc to cancel.",
            _ => "Click a wire or label to use its voltage, a part to use its current. Esc to cancel.",
        };
        var tool = new PickTool(
            help,
            id => NameOf(id, use) is null ? ProbeTarget.Nothing : editor.Sheet?.Find(id) is ComponentInstance ? ProbeTarget.Current : ProbeTarget.Voltage,
            id => picked(NameOf(id, use)!),
            ended);
        editor.StartPicking(tool);
        return tool;
    }

    public void Cancel(SchematicTool tool)
    {
        if (ReferenceEquals(editor.Tool, tool))
        {
            editor.Tool = null;
        }
    }

    private IReadOnlyList<string> Adjustable()
    {
        Update();
        return _adjustable ??= OptimizationTargets.Names(editor.Session.Schematic, editor.Library);
    }

    private SourceMap Update()
    {
        var now = (editor.Session.Schematic, editor.Catalog, editor.Simulator.Dialect.Id);
        if (_for != now)
        {
            _for = now;
            _adjustable = null;
            var document = new Elaborator(editor.Library).Elaborate(now.Schematic, new SimulationProfile("Names", new OperatingPoint()), "Names").Document;
            _map = document.SourceMap;
            _logic = new LogicNets(document);
            _digitalNodes = _logic.Nets.Select(n => n.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _nodesWithLogic = _logic.PathsWithLogic.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _digital = now.Id != NgspiceDialect.DialectId ? [] : [.. _logic.Nets.Select(n => _map.NodeOf(n.Path)?.DisplayName).OfType<string>()];
            _elements = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).DistinctBy(e => e.Origin.Object).ToDictionary(e => e.Origin.Object);
        }

        return _map;
    }

    /// <summary>The nets the user named come before the numbered ones, and those of the top level before those in blocks.</summary>
    private IEnumerable<string> Voltages(SourceMap map)
    {
        var numbered = editor.Checks?.Connectivity.Nets.Where(n => n.NameSource == Schematic.Connectivity.NetNameSource.Auto).Select(n => n.Key).ToHashSet() ?? [];
        return map.Nodes.Values
            .Where(n => n.Node != "0")
            .OrderBy(n => numbered.Contains(n.Net)).ThenBy(n => n.Path.Blocks.Length).ThenBy(n => n.DisplayName, NaturalComparer.Instance)
            .Select(n => $"V({n.DisplayName})");
    }

    private string Prefix(ElementInfo element) => _elements.GetValueOrDefault(element.Component)?.Definition.SpicePrefix ?? "";

    private bool IsPort(ElementInfo element) => _elements.GetValueOrDefault(element.Component)?.Definition.Reference.Equals(BasicLibrary.RfPort.Reference, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The S-parameters, as they are and in dB, and what else there is.</summary>
    private static IReadOnlyList<string> OfPorts(int ports, bool noise)
    {
        var names = RfPorts.ResultNames(ports, noise);
        var scattering = names.Where(n => n[0] == 'S').ToList();
        return [.. scattering, .. scattering.Select(n => $"dB({n})"), .. names.Skip(scattering.Count)];
    }

    private bool IsSource(ElementInfo element) => Prefix(element) is "V" or "I";

    /// <summary>A voltage source at the top level.</summary>
    private bool IsVoltageSource(ElementInfo element) => element.Path.IsRoot && Prefix(element) is "V";

    private bool AddsNoise(ElementInfo element) => Prefix(element) is "R" or "D" or "Q" or "M" or "J" or "X";

    /// <summary>The current of a part: of the collector or drain for a transistor. A block has one per pin, so none of its own.</summary>
    private string? CurrentOf(ElementInfo element) => Prefix(element) switch
    {
        "" or "X" or "K" or "A" => null,
        "Q" => $"Ic({element.DisplayName})",
        "M" or "J" or "Z" => $"Id({element.DisplayName})",
        _ => $"I({element.DisplayName})",
    };

    /// <summary>The parameters the sheets and directives define, and those the parts use without one.</summary>
    private List<string> Parameters()
    {
        var sheets = editor.Session.Schematic.Sheets;
        var defined = sheets.SelectMany(s => s.Directives).SelectMany(d => ParamLine().Matches(d.Text)).SelectMany(m => Name().Matches(m.Groups["list"].Value)).Select(m => m.Groups["name"].Value);
        var used = sheets.SelectMany(s => s.Components).SelectMany(c => c.Properties).SelectMany(p => Braced().Matches(p.Value)).Select(m => m.Groups["name"].Value);
        return [.. sheets.SelectMany(s => s.Parameters).Select(p => p.Name).Concat(defined).Concat(used).Distinct(StringComparer.OrdinalIgnoreCase).Order(NaturalComparer.Instance)];
    }

    [GeneratedRegex(@"^\s*\.param\s+(?<list>.*(\n\+.*)*)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ParamLine();

    [GeneratedRegex(@"(?<![\w{(])(?<name>[A-Za-z_]\w*)\s*=")]
    private static partial Regex Name();

    [GeneratedRegex(@"\{\s*(?<name>[A-Za-z_]\w*)\s*\}")]
    private static partial Regex Braced();
}
