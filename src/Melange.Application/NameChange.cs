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
/// A schematic edit that gives nets or parts other names, with everything that refers to them by name: measurements, the
/// output of a noise analysis, swept sources, saved signals, directives and expressions in part values, all in one undo step. Named
/// expressions and plot layouts are not undo steps; the session changes them along with it.
/// </summary>
public sealed record NameChange(SchematicEdit Edit, ChangedNames Names) : ProjectEdit
{
    public override string Label => Edit.Label;

    /// <summary>Works out which names an edit changes; when it changes none, the edit itself is all there is.</summary>
    /// <param name="edit">The edit, such as a <see cref="RenameNet"/> or a <see cref="SetDesignator"/>.</param>
    /// <param name="document">What it is applied to.</param>
    /// <param name="catalog">The parts, for their pins.</param>
    /// <param name="dialect">Decides what the nodes are called in directives.</param>
    /// <exception cref="EditException">The edit cannot be made.</exception>
    public static ProjectEdit For(SchematicEdit edit, SchematicDocument document, IComponentCatalog catalog, INetlistDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalog);
        var names = ChangedNames.Between(new NameSnapshot(document, catalog, dialect), new NameSnapshot(edit.Apply(document), catalog, dialect));
        return names.IsEmpty ? new SchematicChange(edit) : new NameChange(edit, names);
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

/// <summary>
/// Old names of nets and parts, each with the new one, as the user sees them (<c>X1:out</c> in a block); ignoring case.
/// </summary>
public sealed partial class NamePairs
{
    private static readonly ImmutableDictionary<string, string> None = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase);

    internal NamePairs(ImmutableDictionary<string, string> nets, ImmutableDictionary<string, string> parts, ImmutableDictionary<string, string>? noise = null)
    {
        Nets = nets;
        Parts = parts;
        Noise = noise ?? parts;
    }

    public static NamePairs Empty { get; } = new(None, None);

    public ImmutableDictionary<string, string> Nets { get; }

    public ImmutableDictionary<string, string> Parts { get; }

    /// <summary>
    /// The parts that no net shares its name with. In noise results <c>V(R1)</c> is what a part adds, and a text does not
    /// say which results it is about.
    /// </summary>
    private ImmutableDictionary<string, string> Noise { get; }

    public bool IsEmpty => Nets.IsEmpty && Parts.IsEmpty;

    /// <summary>A text with the new names in its voltages and currents, such as <c>V(out)</c>, <c>V(a,b)</c>, <c>D(clk)</c> and <c>I(R1)</c>.</summary>
    public string In(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return IsEmpty ? text : Signal().Replace(text, m =>
        {
            var isVoltage = m.Groups["kind"].Value is "V" or "v" or "D" or "d";
            return $"{m.Groups["kind"].Value}({NameInside().Replace(m.Groups["names"].Value, n => (isVoltage ? Nets.GetValueOrDefault(n.Value) ?? OfBus(n.Value) ?? Owner(Noise, n.Value, '.') : Owner(Parts, n.Value, SourceMap.PathSeparator)) ?? n.Value)})";
        });
    }

    /// <summary>The new name of a bus, when its nets have new names that make one again.</summary>
    private string? OfBus(string name) =>
        BusName.TryParse(name, out var bus) && bus.Nets.All(Nets.ContainsKey) ? BusName.Of([.. bus.Nets.Select(n => Nets[n])])?.ToString() : null;

    /// <summary>A vector of noise results with the new names: there it is always of a part.</summary>
    internal string InNoise(string text) => new NamePairs(None, Parts).In(text);

    /// <summary>These changes and then others.</summary>
    internal NamePairs Then(NamePairs next)
    {
        return new NamePairs(Both(Nets, next.Nets), Both(Parts, next.Parts), Both(Noise, next.Noise));

        static ImmutableDictionary<string, string> Both(ImmutableDictionary<string, string> first, ImmutableDictionary<string, string> second)
        {
            var both = second.ToBuilder();
            foreach (var (from, to) in first)
            {
                both[from] = second.GetValueOrDefault(to, to);
            }

            return both.ToImmutable();
        }
    }

    /// <summary>The new name of a part, also with a pin (<c>X1:in</c>) or what it adds the noise with (<c>Q1.flicker</c>) after it.</summary>
    private static string? Owner(ImmutableDictionary<string, string> parts, string name, char separator)
    {
        var end = name.LastIndexOf(separator);
        return parts.GetValueOrDefault(name) ?? (end > 0 && parts.TryGetValue(name[..end], out var owner) ? owner + name[end..] : null);
    }

    [GeneratedRegex(@"(?<![\w.])(?<kind>V|D|I[xbcedgs]?)\((?<names>[^()]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Signal();

    [GeneratedRegex(@"[^\s,]+")]
    private static partial Regex NameInside();
}

/// <summary>The nets and parts of a document and what each is called, on the sheets and in the netlist.</summary>
internal sealed class NameSnapshot
{
    private readonly Func<string, bool> _isNodeName;

    public NameSnapshot(SchematicDocument document, IComponentCatalog catalog, INetlistDialect? dialect)
    {
        _isNodeName = dialect is null ? SpiceNames.IsPlain : dialect.IsNodeName;
        Document = document;
        var netlist = new Elaborator(catalog).Elaborate(document, new SimulationProfile("Names", new OperatingPoint()), "Names", dialect).Document;
        Map = netlist.SourceMap;
        Controlled = [.. netlist.Elements.Concat(netlist.Subcircuits.SelectMany(s => s.Elements)).Where(e => e.Definition.SpicePrefix is "F" or "H").Select(e => e.Origin.Object)];
        Connectivity = new NetExtractor(new CatalogPinResolver(BlockCatalog.For(catalog, document))).Extract(document);
        Hierarchy = SheetHierarchy.Of(document);
    }

    public SchematicDocument Document { get; }

    public SourceMap Map { get; }

    /// <summary>The sources controlled by a current: their value starts with the name of the source it flows through.</summary>
    public ImmutableHashSet<ObjectId> Controlled { get; }

    public ConnectivityResult Connectivity { get; }

    public SheetHierarchy Hierarchy { get; }

    /// <summary>What a net is called in the netlist of its own sheet.</summary>
    public string NodeName(Net net) => net.IsGround ? "0" : _isNodeName(net.Name) ? net.Name : SpiceNames.Sanitize(net.Name);

    /// <summary>The net that something is on which identifies a net, maybe of another snapshot.</summary>
    public Net? NetOf(NetKey key) => Connectivity.NetOf(key);
}

/// <summary>
/// The names nets and parts have after a change, by those they had. Names that are still in use are not in it: when one of two
/// labels gets another name, what refers to the old one still finds it.
/// </summary>
public sealed partial class ChangedNames
{
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>Names in the simulator's netlist, as directives and part values of the top level have them.</summary>
    private readonly NamePairs _nodes;

    /// <summary>The same inside each sheet that is used as a block.</summary>
    private readonly ImmutableDictionary<ObjectId, NamePairs> _inBlocks;

    private readonly ImmutableHashSet<ObjectId> _controlled;

    private ChangedNames(NamePairs names, NamePairs old, NamePairs nodes, ImmutableDictionary<ObjectId, NamePairs> inBlocks, ImmutableHashSet<ObjectId> controlled)
    {
        New = names;
        Old = old;
        _nodes = nodes;
        _inBlocks = inBlocks;
        _controlled = controlled;
    }

    /// <summary>The new names, by the old ones, as the user sees them.</summary>
    internal NamePairs New { get; }

    /// <summary>The way back: without names that were another net's before, which now stand for both.</summary>
    internal NamePairs Old { get; }

    internal bool IsEmpty => New.IsEmpty && _nodes.IsEmpty && _inBlocks.IsEmpty;

    internal static ChangedNames Between(NameSnapshot before, NameSnapshot after)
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

        var parts = ImmutableDictionary.CreateBuilder<string, string>(Comparer);
        var oldParts = ImmutableDictionary.CreateBuilder<string, string>(Comparer);
        var elements = ImmutableDictionary.CreateBuilder<string, string>(Comparer);
        var inSheets = new Dictionary<ObjectId, ImmutableDictionary<string, string>.Builder>();
        var partsNow = after.Map.Elements.Values.SelectMany(e => new[] { e.Element, e.DisplayName }).ToHashSet(Comparer);
        foreach (var was in before.Map.Elements.Values.OrderBy(e => e.Element, StringComparer.Ordinal))
        {
            if (after.Map.ElementOf(was.Path, was.Component) is not { } now)
            {
                continue;
            }

            if (!partsNow.Contains(was.Element))
            {
                elements[was.Element] = now.Element;
                parts.TryAdd(was.Element, now.DisplayName);
                if (!was.Path.IsRoot && Last(was.Element) is var local && !Comparer.Equals(local, Last(now.Element)))
                {
                    var sheet = before.Document.FindSheetOf(was.Component)!.Id;
                    if (!inSheets.TryGetValue(sheet, out var inSheet))
                    {
                        inSheets[sheet] = inSheet = ImmutableDictionary.CreateBuilder<string, string>(Comparer);
                    }

                    inSheet[local] = Last(now.Element);
                }
            }

            if (!partsNow.Contains(was.DisplayName))
            {
                parts[was.DisplayName] = now.DisplayName;
                oldParts[now.DisplayName] = was.DisplayName;
            }
        }

        var inBlocks = ImmutableDictionary.CreateBuilder<ObjectId, NamePairs>();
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
                inBlocks[sheet] = new NamePairs(local.ToImmutable(), NamePairs.Empty.Parts);
            }
        }

        foreach (var (sheet, inSheet) in inSheets)
        {
            inBlocks[sheet] = new NamePairs(inBlocks.GetValueOrDefault(sheet, NamePairs.Empty).Nets, inSheet.ToImmutable());
        }

        return new ChangedNames(
            Pairs(names, parts, shownBefore),
            Pairs(old, oldParts, after.Map.Nodes.Values.Select(n => n.DisplayName).ToHashSet(Comparer)),
            new NamePairs(nodes.ToImmutable(), elements.ToImmutable()),
            inBlocks.ToImmutable(),
            before.Controlled);

        static NamePairs Pairs(ImmutableDictionary<string, string>.Builder nets, ImmutableDictionary<string, string>.Builder parts, HashSet<string> netNames) =>
            new(nets.ToImmutable(), parts.ToImmutable(), parts.ToImmutable().RemoveRange(parts.Keys.Where(netNames.Contains)));

        static string Last(string path) => path[(path.LastIndexOf(SourceMap.PathSeparator) + 1)..];

        // Whether a net of now was a part of one from before, and so kept the name when the net came apart.
        bool IsPartOf(NetKey was, NetKey? now) => now is { } key && before.NetOf(key)?.Key == was;
    }

    internal ImmutableList<NamedExpression> Forward(ImmutableList<NamedExpression> expressions) => In(expressions, New);

    internal ImmutableList<NamedExpression> Back(ImmutableList<NamedExpression> expressions) => In(expressions, Old);

    internal PlotLayout Forward(PlotLayout layout) => In(layout, New);

    internal PlotLayout Back(PlotLayout layout) => In(layout, Old);

    private static ImmutableList<NamedExpression> In(ImmutableList<NamedExpression> expressions, NamePairs names) =>
        expressions.ConvertAll(e => e with { Formula = names.In(e.Formula) });

    private static PlotLayout In(PlotLayout layout, NamePairs names) => layout with
    {
        Vectors = [.. layout.Vectors.Select(v => names.In(v)).Distinct(Comparer)],
        Expressions = [.. layout.Expressions.Select(e => names.In(e)).Distinct(Comparer)],
    };

    internal SimulationProfile In(SimulationProfile profile)
    {
        var changed = profile with
        {
            Analysis = profile.Analysis switch
            {
                Noise noise => noise with { Output = Signal(noise.Output), Source = Source(noise.Source) },
                TransferFunction tf => tf with { Output = Signal(tf.Output), Source = Source(tf.Source) },
                DcSweep sweep => sweep with { Source = Source(sweep.Source) },
                var other => other,
            },
            Sweeps = [.. profile.Sweeps.Select(s => s.Kind == SweepTargetKind.Source ? s with { Target = Source(s.Target) } : s)],

            // In the results of a noise analysis V(R1) is of a part, not a net; only its output is a net.
            Measurements = [.. profile.Measurements.Select(m => In(m, profile.Analysis is Noise ? New.InNoise : New.In))],
            Saves = [.. profile.Saves.Select(Signal)],
            Optimization = profile.Optimization is not { } optimization ? null : optimization with
            {
                Variables = [.. optimization.Variables.Select(v => v with { Name = Source(v.Name) })],
                Goals = [.. optimization.Goals.Select(g => g.Quantity == GoalQuantity.Measurement ? g : g with { Of = Signal(g.Of) })],
            },
        };
        return changed.Equals(profile) ? profile : changed;
    }

    private static Measurement In(Measurement measurement, Func<string, string> signal)
    {
        return measurement switch
        {
            RangeMeasurement m => m with { Vector = signal(m.Vector) },
            ValueAtMeasurement m => m with { Vector = signal(m.Vector) },
            ValueWhenMeasurement m => m with { Vector = signal(m.Vector), When = At(m.When) },
            IntervalMeasurement m => m with { Trigger = At(m.Trigger), Target = At(m.Target) },
            _ => measurement,
        };

        Crossing At(Crossing crossing) => crossing with { Vector = signal(crossing.Vector) };
    }

    private string Signal(string signal) => New.In(signal);

    private string Source(string source) => New.Parts.GetValueOrDefault(source, source);

    /// <summary>A part's value; one controlled by a current starts with the name of a source.</summary>
    private string InValue(ObjectId id, string value, NamePairs names)
    {
        if (_controlled.Contains(id) && Word().Match(value) is { Success: true } first && names.Parts.TryGetValue(first.Value, out var name))
        {
            value = value.Remove(first.Index, first.Length).Insert(first.Index, name);
        }

        return names.In(value);
    }

    /// <summary>The document with the names in its directives and part values changed.</summary>
    internal SchematicDocument InTexts(SchematicDocument document)
    {
        foreach (var sheet in document.Sheets)
        {
            var isBlock = SheetHierarchy.Of(document).IsBlock(sheet.Id);
            var names = isBlock ? _inBlocks.GetValueOrDefault(sheet.Id, NamePairs.Empty) : _nodes;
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
                    if (InValue(component.Id, value, names) is var text && text != value)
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

    /// <summary>The lines of a directive; also the bare names of nodes and parts, in parts written as text and in analyses.</summary>
    private static string InDirective(string text, NamePairs names)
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
                var (from, to) = PartsIn(first, words);
                for (var at = words.Count - 1; at > 0; at--)
                {
                    var word = words[at];
                    if ((at <= nodes && names.Nets.TryGetValue(word.Value, out var name)) || (at >= from && at < to && names.Parts.TryGetValue(word.Value, out name)))
                    {
                        lines[i] = lines[i].Remove(word.Index, word.Length).Insert(word.Index, name);
                    }
                }

                lines[i] = names.In(lines[i]);
            }

            if (first.Equals(".ends", StringComparison.OrdinalIgnoreCase))
            {
                depth = Math.Max(depth - 1, 0);
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>Which of the words are parts: the sources an analysis is about, those that control others, and coupled inductors.</summary>
    private static (int From, int To) PartsIn(string first, MatchCollection words) => first.ToUpperInvariant() switch
    {
        ".DC" or ".TF" or ".NOISE" or ".NET" => (1, words.Count),
        ".STEP" when words.Count > 1 && !words.Any(w => w.Value.Equals("param", StringComparison.OrdinalIgnoreCase)) => (1, Math.Min(3, words.Count)),
        ['F' or 'H', ..] when words.Count > 3 => (3, 4),
        ['K', ..] => (1, words.Count),
        _ => (0, 0),
    };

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

    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();
}
