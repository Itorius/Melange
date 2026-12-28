using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;
using Melange.Netlist;

namespace Melange.Simulators.LTspice;

/// <summary>
/// Writes LTspice netlists (<c>.net</c>). Syntax follows LTspice's own reference: the first line
/// is the title, waveforms stay exact unless the profile allows compression
/// (<c>.options plotwinsize=0</c>), and the netlist ends with <c>.end</c>. Lines end in LF.
/// </summary>
public sealed partial class LTspiceDialect : INetlistDialect
{
    public const string DialectId = "ltspice";

    public string Id => DialectId;

    public const string UnsupportedAnalysisCode = "ltspice.unsupported-analysis";
    public const string UnknownSweepSourceCode = "ltspice.unknown-sweep-source";
    public const string UnknownNoiseSourceCode = "ltspice.unknown-noise-source";
    public const string UnknownNoiseOutputCode = "ltspice.unknown-noise-output";
    public const string UnknownSaveCode = "ltspice.unknown-save";
    public const string DirectiveConflictCode = "ltspice.directive-conflict";
    public const string ElementNotWrittenCode = "ltspice.element-not-written";
    public const string UnknownStepSourceCode = "ltspice.unknown-step-source";
    public const string UnknownMeasureVectorCode = "ltspice.unknown-measure-vector";

    private static readonly string[] AnalysisCards = [".op", ".dc", ".ac", ".tran", ".noise", ".tf", ".fra"];

    /// <summary>
    /// LTspice takes names such as <c>+V</c>, <c>-15</c>, <c>$G_VDD</c> and <c>a/b</c> everywhere, also inside <c>V(...)</c>.
    /// Not a <c>$</c> at the end. Confirmed with LTspice 26.2.1.
    /// </summary>
    public bool IsNodeName(string name) => NodeName().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z0-9_+\-/.#~@!&%<>^$]*[A-Za-z0-9_+\-/.#~@!&%<>^]\z", RegexOptions.CultureInvariant)]
    private static partial Regex NodeName();

    public IEnumerable<Diagnostic> Validate(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var diagnostics = new List<Diagnostic>();

        // A missing analysis is the profile's problem, reported by elaboration.
        switch (document.Profile.Analysis)
        {
            case null or OperatingPoint or Ac or Tran:
                break;
            case DcSweep dc:
                if (!(FindElement(document, dc.Source) is { } swept ? swept.Definition.SpicePrefix is "V" or "I" : dc.IsTemperature))
                {
                    diagnostics.Add(Diagnostic.Error(UnknownSweepSourceCode, $"The DC sweep source {dc.Source} is not a voltage or current source in this circuit, or temp for the temperature."));
                }

                break;
            case Noise noise:
                if (FindElement(document, noise.Source) is not { Definition.SpicePrefix: "V" or "I" })
                {
                    diagnostics.Add(Diagnostic.Error(UnknownNoiseSourceCode, $"The noise input {noise.Source} is not a voltage or current source in this circuit."));
                }

                if (Noise.Nets(noise.Output) is not null && MapVector(document, noise.Output) is null)
                {
                    diagnostics.Add(Diagnostic.Error(UnknownNoiseOutputCode, $"The noise output {noise.Output} does not name a net of this circuit."));
                }

                break;
            case var other:
                diagnostics.Add(Diagnostic.Error(UnsupportedAnalysisCode, $"LTspice netlists cannot express {other.GetType().Name}."));
                break;
        }

        foreach (var save in document.Profile.Saves.Where(s => MapVector(document, s) is null))
        {
            diagnostics.Add(Diagnostic.Warning(UnknownSaveCode, $"The saved vector {save} does not name a node or element of this circuit."));
        }

        foreach (var sweep in document.Profile.Sweeps.Where(s => s.Kind == SweepTargetKind.Source))
        {
            if (!(FindElement(document, sweep.Target) is { } swept ? swept.Definition.SpicePrefix is "V" or "I" : sweep.IsTemperature))
            {
                diagnostics.Add(Diagnostic.Error(UnknownStepSourceCode, $"The swept source {sweep.Target} is not a voltage or current source in this circuit, or temp for the temperature."));
            }
        }

        foreach (var measurement in document.Profile.Measurements)
        {
            foreach (var vector in Vectors(measurement).Where(v => MapResult(document, v) is null))
            {
                diagnostics.Add(Diagnostic.Warning(UnknownMeasureVectorCode, $"Measurement {measurement.Name} uses {vector}, which {(document.Profile.Analysis is Noise ? "is not V(onoise), V(inoise) or a part, such as V(R1)" : "does not name a node or element of this circuit")}."));
            }
        }

        foreach (var directive in document.RawDirectives.Concat(document.Subcircuits.SelectMany(s => s.RawDirectives)))
        {
            foreach (var line in directive.Text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()))
            {
                var card = line.Split([' ', '\t'], 2)[0].ToLowerInvariant();
                var conflict =
                    AnalysisCards.Contains(card) ? $"'{line}' adds an analysis next to the profile's; set the analysis in the profile instead." :
                    card == ".end" ? "'.end' in a directive cuts off the rest of the netlist." :
                    card.StartsWith(".opt", StringComparison.Ordinal) && line.Contains("plotwinsize", StringComparison.OrdinalIgnoreCase) ? "plotwinsize is set by the profile's waveform compression setting." :
                    null;
                if (conflict is not null)
                {
                    diagnostics.Add(Diagnostic.Warning(DirectiveConflictCode, conflict).For(directive.Origin.Object));
                }
            }
        }

        return diagnostics;
    }

    public NetlistArtifact Write(NetlistDocument document, NetlistWriteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var diagnostics = new DiagnosticCollector();
        diagnostics.AddRange(Validate(document));

        var tolerances = new LTspiceTolerances(document);
        var text = new NetlistTextBuilder();
        text.Line("* " + OneLine(document.Title));

        WriteElements(document.Elements, null);

        // Sheets used as blocks: one .subckt each, however many blocks use it.
        foreach (var subcircuit in document.Subcircuits)
        {
            List<string> parameters = [.. subcircuit.Parameters.Select(p => $"{p.Name}={p.Default}"), .. tolerances.ParametersOf(subcircuit)];
            text.Line(string.Join(' ', [".subckt", subcircuit.Name, .. subcircuit.Ports])
                + (parameters.Count == 0 ? "" : " params: " + string.Join(' ', parameters)));
            WriteElements(subcircuit.Elements, subcircuit.Sheet);
            foreach (var directive in subcircuit.RawDirectives)
            {
                text.Line(directive.Text, directive.Origin);
            }

            text.Line($".ends {subcircuit.Name}");
        }

        if (!document.GlobalNodes.IsEmpty)
        {
            text.Line(".global " + string.Join(' ', document.GlobalNodes));
        }

        foreach (var line in LTspiceModels.Lines(document))
        {
            text.Line(line);
        }

        foreach (var line in AnalysisLines(document).Concat(tolerances.Lines()).Concat(OutputLines(document)))
        {
            text.Line(line);
        }

        if (!document.Profile.Saves.IsEmpty)
        {
            text.Line(SaveLine(document));
        }
        else if (!document.Subcircuits.IsEmpty && !HasSaveDirective(document) && document.Profile.Analysis is not Noise)
        {
            foreach (var line in SaveEverything(document))
            {
                text.Line(line);
            }
        }

        foreach (var directive in document.RawDirectives)
        {
            text.Line(directive.Text, directive.Origin);
        }

        text.Line(".end");

        return new NetlistArtifact(text.Text, ".net", document.SourceMap.WithLines(text.Origins), diagnostics.ToList()) { Tolerance = document.Tolerance };

        void WriteElements(IEnumerable<NetlistElement> elements, ObjectId? sheet)
        {
            foreach (var element in elements.Select(e => tolerances.Apply(e, sheet)))
            {
                var line = element.Definition.Render(element.Origin.Object, element.Name, element.Nodes, element.Properties, DialectId);

                // Value problems were reported by elaboration; only what depends on the dialect is new here.
                diagnostics.AddRange(line.Diagnostics.Where(d => d.Code == LibraryCodes.UnusedParameter));
                if (line.Text is not null)
                {
                    text.Line(line.Text + tolerances.PassedBy(element, sheet), element.Origin);
                }
                else
                {
                    // Never drop a part silently: mark the gap in the text and make the artifact an error.
                    text.Line($"* {element.Name} not written: {string.Join(" ", line.Diagnostics.Select(d => d.Message))}".ReplaceLineEndings(" "), element.Origin);
                    diagnostics.Add(Diagnostic.Error(ElementNotWrittenCode, $"{element.Designator} could not be written to the netlist.").For(element.Origin.Object));
                }
            }
        }
    }

    public IReadOnlyList<string> ProfileLines(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return [.. AnalysisLines(document), .. OutputLines(document), .. document.Profile.Saves.IsEmpty ? [] : new[] { SaveLine(document) }];
    }

    /// <summary>The analysis and its sweeps.</summary>
    private static IEnumerable<string> AnalysisLines(NetlistDocument document) =>
        (AnalysisLine(document, document.Profile.Analysis) is { } analysis ? [analysis] : Array.Empty<string>())
            .Concat(document.Profile.Sweeps.Select(s => StepLine(document, s)));

    /// <summary>The measurements and options.</summary>
    private static IEnumerable<string> OutputLines(NetlistDocument document) =>
        document.Profile.Measurements.Select(m => MeasureLine(document, m)).OfType<string>()
            .Concat(document.Profile.CompressWaveforms ? [] : [".options plotwinsize=0"])
            .Concat(document.Profile.Options.Where(o => document.Profile.CompressWaveforms || o.Key != "plotwinsize").Select(o => $".options {o.Key}={o.Value}"));

    private static string SaveLine(NetlistDocument document) =>
        ".save " + string.Join(' ', document.Profile.Saves.Select(s => MapVector(document, s) ?? s));

    private static bool HasSaveDirective(NetlistDocument document) =>
        document.RawDirectives.Any(d => d.Text.ReplaceLineEndings("\n").Split('\n').Any(l => l.TrimStart().StartsWith(".save", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// LTspice leaves out what is inside subcircuits unless it is asked for, and then saves only that. A wildcard stays
    /// on its level, so there is one line for the top level and one per block, all of which count.
    /// </summary>
    private static IEnumerable<string> SaveEverything(NetlistDocument document)
    {
        var levels = document.SourceMap.Elements.Values
            .Select(e => e.Element[..(e.Element.LastIndexOf(SourceMap.PathSeparator) + 1)])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        var prefixes = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).Select(e => e.Definition.SpicePrefix.ToUpperInvariant()).ToHashSet();
        string[] kinds =
        [
            "V", "I", "Ix",
            .. prefixes.Contains("Q") ? ["Ic", "Ib", "Ie"] : (string[])[],
            .. prefixes.Overlaps(["M", "J"]) ? ["Id", "Ig", "Is"] : (string[])[],
        ];
        return levels.Select(level => ".save " + string.Join(' ', kinds.Select(k => $"{k}({level}*)")));
    }

    /// <summary>The element a user name refers to: its netlist name or its designator.</summary>
    private static NetlistElement? FindElement(NetlistDocument document, string name) =>
        document.Elements.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? document.Elements.FirstOrDefault(e => string.Equals(e.Designator, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>An element inside a block, by its path in netlist names or in the user's (<c>X1:R1</c>).</summary>
    private static ElementInfo? FindInBlock(NetlistDocument document, string path) =>
        document.SourceMap.ElementOf(path)
        ?? document.SourceMap.Elements.Values.FirstOrDefault(e => string.Equals(e.DisplayName, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>A node by its netlist name or the user's net name.</summary>
    private static string? FindNode(NetlistDocument document, string name) =>
        document.SourceMap.NodeOf(name)?.Node
        ?? document.SourceMap.Nodes.Values.FirstOrDefault(n => string.Equals(n.DisplayName, name, StringComparison.OrdinalIgnoreCase))?.Node;

    /// <summary>
    /// Rewrites <c>V(net)</c>, <c>V(a,b)</c> and <c>I(element)</c> with netlist names; null when a
    /// name is unknown. Other forms (wildcards, device currents such as <c>Ib(Q1)</c>) pass through.
    /// </summary>
    private static string? MapVector(NetlistDocument document, string vector)
    {
        var open = vector.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !vector.EndsWith(')') || vector.Contains('*', StringComparison.Ordinal) || vector.Contains('?', StringComparison.Ordinal))
        {
            return vector;
        }

        var kind = vector[..open];
        var arguments = vector[(open + 1)..^1].Split(',');
        if (kind.Equals("V", StringComparison.OrdinalIgnoreCase))
        {
            var nodes = arguments.Select(a => FindNode(document, a.Trim())).ToList();
            return nodes.Any(n => n is null) ? null : $"V({string.Join(',', nodes)})";
        }

        if (kind.Equals("I", StringComparison.OrdinalIgnoreCase) && arguments.Length == 1)
        {
            var name = arguments[0].Trim();
            return FindElement(document, name)?.Name is { } element ? $"I({element})"
                : FindInBlock(document, name) is { } inside ? $"I({inside.Element})"
                : null;
        }

        return vector;
    }

    /// <summary>
    /// A vector of the profile's results in netlist names. Noise results have the names of parts where others have those of
    /// nets: <c>V(R1)</c> is what R1 adds to the output noise.
    /// </summary>
    private static string? MapResult(NetlistDocument document, string vector)
    {
        if (document.Profile.Analysis is not Noise || !vector.StartsWith("V(", StringComparison.OrdinalIgnoreCase) || !vector.EndsWith(')'))
        {
            return MapVector(document, vector);
        }

        var name = vector[2..^1].Trim();
        return name.ToLowerInvariant() is "onoise" or "inoise" ? vector
            : (FindElement(document, name)?.Name ?? FindInBlock(document, name)?.Element) is { } element ? $"V({element})"
            : null;
    }

    private static string? AnalysisLine(NetlistDocument document, SimulationAnalysis? analysis) => analysis switch
    {
        OperatingPoint => ".op",
        DcSweep dc => $".dc {FindElement(document, dc.Source)?.Name ?? dc.Source} {Spice(dc.Start)} {Spice(dc.Stop)} {Spice(dc.Increment)}",
        Ac ac => $".ac {Frequencies(ac.Sweep, ac.Points, ac.Start, ac.Stop, ac.Frequencies)}",
        Noise noise => $".noise {MapVector(document, noise.Output) ?? noise.Output} {FindElement(document, noise.Source)?.Name ?? noise.Source} {Frequencies(noise.Sweep, noise.Points, noise.Start, noise.Stop, noise.Frequencies)}",
        Tran tran => TranLine(tran),
        _ => null,
    };

    private static string TranLine(Tran tran)
    {
        // .tran <Tstop> or .tran <Tstep> <Tstop> [<Tstart> [<dTmax>]]; positional, so a missing step is 0.
        var parts = new List<string>();
        if (tran.Step is null && tran.Start is null && tran.MaxStep is null)
        {
            parts.Add(Spice(tran.Stop.Value));
        }
        else
        {
            parts.Add(Spice(tran.Step?.Value ?? 0));
            parts.Add(Spice(tran.Stop.Value));
            if (tran.Start is not null || tran.MaxStep is not null)
            {
                parts.Add(Spice(tran.Start?.Value ?? 0));
            }

            if (tran.MaxStep is { } maxStep)
            {
                parts.Add(Spice(maxStep.Value));
            }
        }

        if (tran.UseInitialConditions)
        {
            parts.Add("uic");
        }

        if (tran.Startup)
        {
            parts.Add("startup");
        }

        return ".tran " + string.Join(' ', parts);
    }

    /// <summary>
    /// <c>.step [dec|oct] param &lt;name&gt; &lt;start&gt; &lt;stop&gt; &lt;increment|points&gt;</c>, with the source's netlist
    /// name in place of <c>param &lt;name&gt;</c> for a source, and <c>list v1 v2 ...</c> for a list.
    /// </summary>
    private static string StepLine(NetlistDocument document, ParameterSweep sweep)
    {
        var parts = new List<string> { ".step" };
        if (sweep.Spacing is SweepSpacing.Decade or SweepSpacing.Octave)
        {
            parts.Add(sweep.Spacing == SweepSpacing.Decade ? "dec" : "oct");
        }

        if (sweep.Kind == SweepTargetKind.Source)
        {
            parts.Add(FindElement(document, sweep.Target)?.Name ?? sweep.Target);
        }
        else
        {
            parts.Add("param");
            parts.Add(sweep.Target);
        }

        switch (sweep.Spacing)
        {
            case SweepSpacing.List:
                parts.Add("list");
                parts.AddRange(sweep.Values.Select(Spice));
                break;
            case SweepSpacing.Linear:
                parts.Add(Spice(sweep.Start));
                parts.Add(Spice(sweep.Stop));
                parts.Add(Spice(sweep.Increment));
                break;
            default:
                parts.Add(Spice(sweep.Start));
                parts.Add(Spice(sweep.Stop));
                parts.Add(sweep.PointsPerInterval.ToString(CultureInfo.InvariantCulture));
                break;
        }

        return string.Join(' ', parts);
    }

    private static IEnumerable<string> Vectors(Measurement measurement) => measurement switch
    {
        RangeMeasurement range => [range.Vector],
        ValueAtMeasurement at => [at.Vector],
        ValueWhenMeasurement valueWhen => [valueWhen.Vector, valueWhen.When.Vector],
        IntervalMeasurement interval => [interval.Trigger.Vector, interval.Target.Vector],
        _ => [],
    };

    /// <summary>
    /// <c>.meas &lt;analysis&gt; &lt;name&gt; ...</c> in LTspice's syntax, or null for a measurement or analysis it has
    /// no form for.
    /// </summary>
    private static string? MeasureLine(NetlistDocument document, Measurement measurement)
    {
        var analysis = document.Profile.Analysis switch
        {
            OperatingPoint => "OP",
            DcSweep => "DC",
            Ac => "AC",
            Tran => "TRAN",
            Noise => "NOISE",
            _ => null,
        };
        string Vector(string vector) => MapResult(document, vector) ?? vector;
        string WhenText(Crossing crossing) =>
            $"{Vector(crossing.Vector)}={Spice(crossing.Level)} {Edge(crossing.Edge)}={(crossing.Occurrence is { } n ? n.ToString(CultureInfo.InvariantCulture) : "LAST")}";

        var body = measurement switch
        {
            RangeMeasurement range => $"{Statistic(range.Statistic)} {Vector(range.Vector)}"
                + (range.From is { } from ? $" FROM={Spice(from)}" : "")
                + (range.To is { } to ? $" TO={Spice(to)}" : ""),
            ValueAtMeasurement at => $"FIND {Vector(at.Vector)}" + (at.At is { } point ? $" AT={Spice(point)}" : ""),
            ValueWhenMeasurement valueWhen => $"FIND {Vector(valueWhen.Vector)} WHEN {WhenText(valueWhen.When)}",
            IntervalMeasurement interval => $"TRIG {TrigTarg(interval.Trigger)} TARG {TrigTarg(interval.Target)}",
            _ => null,
        };
        return analysis is null || body is null ? null : $".meas {analysis} {measurement.Name} {body}";

        // TRIG and TARG take the level as VAL=, unlike WHEN.
        string TrigTarg(Crossing crossing) =>
            $"{Vector(crossing.Vector)} VAL={Spice(crossing.Level)} {Edge(crossing.Edge)}={(crossing.Occurrence is { } n ? n.ToString(CultureInfo.InvariantCulture) : "LAST")}";
    }

    private static string Statistic(RangeStatistic statistic) => statistic switch
    {
        RangeStatistic.Average => "AVG",
        RangeStatistic.Rms => "RMS",
        RangeStatistic.Min => "MIN",
        RangeStatistic.Max => "MAX",
        RangeStatistic.PeakToPeak => "PP",
        _ => "INTEG",
    };

    private static string Edge(CrossingEdge edge) => edge switch
    {
        CrossingEdge.Rise => "RISE",
        CrossingEdge.Fall => "FALL",
        _ => "CROSS",
    };

    private static string Frequencies(AcSweepType sweep, int points, Frequency start, Frequency stop, IEnumerable<Frequency> list)
    {
        if (sweep == AcSweepType.List)
        {
            return "list " + string.Join(' ', list.Select(f => Spice(f.Value)));
        }

        var type = sweep switch
        {
            AcSweepType.Decade => "dec",
            AcSweepType.Octave => "oct",
            _ => "lin",
        };
        return $"{type} {points.ToString(CultureInfo.InvariantCulture)} {Spice(start.Value)} {Spice(stop.Value)}";
    }

    private static string Spice(double value) => EngineeringNotation.FormatSpice(value);

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");
}
