using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core;
using Melange.IO;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;

namespace Melange.Application;

/// <summary>
/// A schematic edit that gives nets other names, with everything that refers to those nets by name: measurements, the
/// output of a noise analysis, saved signals, directives and expressions in part values, all in one undo step. Named
/// expressions and plot layouts are not undo steps; the session changes them along with it.
/// </summary>
public sealed record NetRename(SchematicEdit Edit, NetNames Names) : ProjectEdit
{
    public override string Label => Edit.Label;

    /// <summary>Works out which names an edit changes; when it changes none, the edit itself is all there is.</summary>
    /// <param name="edit">The edit, such as a <see cref="RenameNet"/>.</param>
    /// <param name="document">What it is applied to.</param>
    /// <param name="catalog">The parts, for their pins.</param>
    /// <param name="dialect">Decides what the nodes are called in directives.</param>
    /// <exception cref="EditException">The edit cannot be made.</exception>
    public static ProjectEdit For(SchematicEdit edit, SchematicDocument document, IComponentCatalog catalog, INetlistDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalog);
        var names = NetNames.Between(new NetSnapshot(document, catalog, dialect), new NetSnapshot(edit.Apply(document), catalog, dialect));
        return names.IsEmpty ? new SchematicChange(edit) : new NetRename(edit, names);
    }

    public override ProjectState Apply(ProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var schematic = Edit.Apply(state.Schematic);
        return state with
        {
            Schematic = Names.InTexts(schematic),
            Profiles = state.Profiles.ConvertAll(Names.In),
            Renames = state.Renames.Add(Names),
        };
    }
}

/// <summary>The nets of a document and what each is called, on the sheets and in the netlist.</summary>
internal sealed class NetSnapshot
{
    private readonly Func<string, bool> _isNodeName;

    public NetSnapshot(SchematicDocument document, IComponentCatalog catalog, INetlistDialect? dialect)
    {
        _isNodeName = dialect is null ? SpiceNames.IsPlain : dialect.IsNodeName;
        Map = new Elaborator(catalog).Elaborate(document, new SimulationProfile("Names", new OperatingPoint()), "Names", dialect).Document.SourceMap;
        Connectivity = new NetExtractor(new CatalogPinResolver(BlockCatalog.For(catalog, document))).Extract(document);
        Hierarchy = SheetHierarchy.Of(document);
    }

    public SourceMap Map { get; }

    public ConnectivityResult Connectivity { get; }

    public SheetHierarchy Hierarchy { get; }

    /// <summary>What a net is called in the netlist of its own sheet.</summary>
    public string NodeName(Net net) => net.IsGround ? "0" : _isNodeName(net.Name) ? net.Name : SpiceNames.Sanitize(net.Name);

    /// <summary>The net that something is on which identifies a net, maybe of another snapshot.</summary>
    public Net? NetOf(NetKey key) => key.PinIndex >= 0
        ? Connectivity.NetOf(key.Object, key.PinIndex)
        : Connectivity.NetsOf(key.Object) is [var net, ..] ? net : null;
}

/// <summary>
/// The names nets have after a change, by those they had. Names that are still a net's are not in it: when one of two
/// labels gets another name, what refers to the old one still finds it.
/// </summary>
public sealed partial class NetNames
{
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>Names in the simulator's netlist, as directives and part values of the top level have them.</summary>
    private readonly ImmutableDictionary<string, string> _nodes;

    /// <summary>The same inside each sheet that is used as a block.</summary>
    private readonly ImmutableDictionary<ObjectId, ImmutableDictionary<string, string>> _inBlocks;

    private NetNames(
        ImmutableDictionary<string, string> names,
        ImmutableDictionary<string, string> old,
        ImmutableDictionary<string, string> nodes,
        ImmutableDictionary<ObjectId, ImmutableDictionary<string, string>> inBlocks)
    {
        New = names;
        Old = old;
        _nodes = nodes;
        _inBlocks = inBlocks;
    }

    /// <summary>The new names, by the old ones, as the user sees them.</summary>
    internal ImmutableDictionary<string, string> New { get; }

    /// <summary>The way back: without names that were another net's before, which now stand for both.</summary>
    internal ImmutableDictionary<string, string> Old { get; }

    internal bool IsEmpty => New.IsEmpty && _nodes.IsEmpty && _inBlocks.IsEmpty;

    internal static NetNames Between(NetSnapshot before, NetSnapshot after)
    {
        var names = ImmutableDictionary.CreateBuilder<string, string>(Comparer);
        var old = ImmutableDictionary.CreateBuilder<string, string>(Comparer);
        var nodes = ImmutableDictionary.CreateBuilder<string, string>(Comparer);
        var shownBefore = before.Map.Nodes.Values.Select(n => n.DisplayName).ToHashSet(Comparer);

        foreach (var was in before.Map.Nodes.Values.OrderBy(n => n.Node, StringComparer.Ordinal))
        {
            if (after.NetOf(was.Net) is not { } net || after.Map.NodeOf(was.Path, net.Key) is not { } now)
            {
                continue;
            }

            if (!Comparer.Equals(was.Node, now.Node) && !IsPartOf(was.Net, after.Map.NodeOf(was.Node)?.Net))
            {
                nodes[was.Node] = now.Node;
                names.TryAdd(was.Node, now.DisplayName);
            }

            if (!Comparer.Equals(was.DisplayName, now.DisplayName) &&
                !IsPartOf(was.Net, after.Map.Nodes.Values.FirstOrDefault(n => Comparer.Equals(n.DisplayName, was.DisplayName))?.Net))
            {
                names[was.DisplayName] = now.DisplayName;
                if (!shownBefore.Contains(now.DisplayName))
                {
                    old[now.DisplayName] = was.DisplayName;
                }
            }
        }

        var inBlocks = ImmutableDictionary.CreateBuilder<ObjectId, ImmutableDictionary<string, string>>();
        foreach (var sheet in before.Connectivity.Nets.Select(n => n.Sheet).OfType<ObjectId>().Distinct().Where(before.Hierarchy.IsBlock))
        {
            var local = ImmutableDictionary.CreateBuilder<string, string>(Comparer);
            foreach (var was in before.Connectivity.Nets.Where(n => n.Sheet == sheet || n.IsGlobal))
            {
                if (after.NetOf(was.Key) is { } now && !Comparer.Equals(before.NodeName(was), after.NodeName(now)) &&
                    !IsPartOf(was.Key, after.Connectivity.Nets.FirstOrDefault(n => (n.Sheet == sheet || n.IsGlobal) && Comparer.Equals(n.Name, was.Name))?.Key))
                {
                    local[before.NodeName(was)] = after.NodeName(now);
                }
            }

            if (local.Count > 0)
            {
                inBlocks[sheet] = local.ToImmutable();
            }
        }

        return new NetNames(names.ToImmutable(), old.ToImmutable(), nodes.ToImmutable(), inBlocks.ToImmutable());

        // Whether a net of now was a part of one from before, and so kept the name when the net came apart.
        bool IsPartOf(NetKey was, NetKey? now) => now is { } key && before.NetOf(key)?.Key == was;
    }

    /// <summary>One change of names after another.</summary>
    internal static ImmutableDictionary<string, string> Then(ImmutableDictionary<string, string> first, ImmutableDictionary<string, string> second)
    {
        var both = second.ToBuilder();
        both.KeyComparer = Comparer;
        foreach (var (from, to) in first)
        {
            both[from] = second.GetValueOrDefault(to, to);
        }

        return both.ToImmutable();
    }

    /// <summary>A text with the nets in its voltages, such as <c>V(out)</c> and <c>V(a,b)</c>, under other names.</summary>
    public static string Replace(string text, IReadOnlyDictionary<string, string> names)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(names);
        return names.Count == 0 ? text : Voltage().Replace(text, m => m.Groups["open"].Value + NetName().Replace(m.Groups["nets"].Value, n => names.GetValueOrDefault(n.Value, n.Value)) + ")");
    }

    internal ImmutableList<NamedExpression> Forward(ImmutableList<NamedExpression> expressions) => In(expressions, New);

    internal ImmutableList<NamedExpression> Back(ImmutableList<NamedExpression> expressions) => In(expressions, Old);

    internal PlotLayout Forward(PlotLayout layout) => In(layout, New);

    internal PlotLayout Back(PlotLayout layout) => In(layout, Old);

    private static ImmutableList<NamedExpression> In(ImmutableList<NamedExpression> expressions, ImmutableDictionary<string, string> names) =>
        expressions.ConvertAll(e => e with { Formula = Replace(e.Formula, names) });

    private static PlotLayout In(PlotLayout layout, ImmutableDictionary<string, string> names) => layout with
    {
        Vectors = [.. layout.Vectors.Select(v => Replace(v, names)).Distinct(Comparer)],
        Expressions = [.. layout.Expressions.Select(e => Replace(e, names)).Distinct(Comparer)],
    };

    internal SimulationProfile In(SimulationProfile profile)
    {
        // In the results of a noise analysis V(R1) is of a part, not a net; only its output is a net.
        var isNoise = profile.Analysis is Noise;
        var changed = profile with
        {
            Analysis = profile.Analysis is Noise noise ? noise with { Output = Signal(noise.Output) } : profile.Analysis,
            Measurements = isNoise ? profile.Measurements : [.. profile.Measurements.Select(In)],
            Saves = [.. profile.Saves.Select(Signal)],
        };
        return changed.Equals(profile) ? profile : changed;
    }

    private Measurement In(Measurement measurement) => measurement switch
    {
        RangeMeasurement m => m with { Vector = Signal(m.Vector) },
        ValueAtMeasurement m => m with { Vector = Signal(m.Vector) },
        ValueWhenMeasurement m => m with { Vector = Signal(m.Vector), When = In(m.When) },
        IntervalMeasurement m => m with { Trigger = In(m.Trigger), Target = In(m.Target) },
        _ => measurement,
    };

    private Crossing In(Crossing crossing) => crossing with { Vector = Signal(crossing.Vector) };

    private string Signal(string signal) => Replace(signal, New);

    /// <summary>The document with the names in its directives and part values changed.</summary>
    internal SchematicDocument InTexts(SchematicDocument document)
    {
        foreach (var sheet in document.Sheets)
        {
            var isBlock = SheetHierarchy.Of(document).IsBlock(sheet.Id);
            var names = isBlock ? _inBlocks.GetValueOrDefault(sheet.Id, ImmutableDictionary<string, string>.Empty) : _nodes;
            var changed = new List<SheetObject>();
            foreach (var directive in sheet.Directives)
            {
                // What is about the whole simulation goes to the top level, wherever it is written.
                var text = InDirective(directive.Text, isBlock && Elaborator.IsWholeCircuit(directive.Text) ? _nodes : names);
                if (text != directive.Text)
                {
                    changed.Add(directive with { Text = text });
                }
            }

            foreach (var component in sheet.Components)
            {
                var properties = component.Properties;
                foreach (var (name, value) in component.Properties)
                {
                    if (Replace(value, names) is var text && text != value)
                    {
                        properties = properties.Set(name, text);
                    }
                }

                if (!ReferenceEquals(properties, component.Properties))
                {
                    changed.Add(component with { Properties = properties });
                }
            }

            if (changed.Count > 0)
            {
                document = document.UpdateSheet(sheet.Id, s => s.With(changed));
            }
        }

        return document;
    }

    /// <summary>The lines of a directive; also the nodes of parts written as text, and of <c>.global</c>.</summary>
    private static string InDirective(string text, ImmutableDictionary<string, string> names)
    {
        if (names.IsEmpty)
        {
            return text;
        }

        var lines = text.Split('\n');
        var depth = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var words = Word().Matches(lines[i]);
            var first = words.Count == 0 ? "" : words[0].Value;
            if (first.Equals(".subckt", StringComparison.OrdinalIgnoreCase))
            {
                depth++; // it has nodes of its own
            }

            if (depth == 0 && !first.StartsWith('*') && !first.StartsWith(';'))
            {
                var nodes = first.Equals(".global", StringComparison.OrdinalIgnoreCase) ? words.Count - 1 : NodesOf(first, words);
                foreach (var node in words.Skip(1).Take(nodes).Reverse())
                {
                    if (names.TryGetValue(node.Value, out var name))
                    {
                        lines[i] = lines[i].Remove(node.Index, node.Length).Insert(node.Index, name);
                    }
                }

                lines[i] = Replace(lines[i], names);
            }

            if (first.Equals(".ends", StringComparison.OrdinalIgnoreCase))
            {
                depth = Math.Max(depth - 1, 0);
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>How many of the words after the name of a part written as text are nodes.</summary>
    private static int NodesOf(string element, MatchCollection words) => element.Length == 0 ? 0 : char.ToUpperInvariant(element[0]) switch
    {
        'R' or 'C' or 'L' or 'V' or 'I' or 'B' or 'D' or 'F' or 'H' or 'W' => 2,
        'J' or 'Z' or 'U' or 'Q' => 3,
        'E' or 'G' or 'S' or 'T' or 'O' or 'M' => 4,
        'A' => 8,

        // The nodes end before the subcircuit's name, which the parameters follow.
        'X' => Math.Max(words.Skip(1).TakeWhile(w => !w.Value.Contains('=', StringComparison.Ordinal) && !w.Value.Equals("params:", StringComparison.OrdinalIgnoreCase)).Count() - 1, 0),
        _ => 0,
    };

    [GeneratedRegex(@"(?<open>(?<![\w.])V\()(?<nets>[^()]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Voltage();

    [GeneratedRegex(@"[^\s,]+")]
    private static partial Regex NetName();

    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();
}
