using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;
using Melange.Netlist;
using static Melange.Netlist.NetlistNames;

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
    public const string UnknownTransferFunctionSourceCode = "ltspice.unknown-tf-source";
    public const string UnknownTransferFunctionOutputCode = "ltspice.unknown-tf-output";
    public const string UnknownSaveCode = "ltspice.unknown-save";
    public const string DirectiveConflictCode = "ltspice.directive-conflict";
    public const string ElementNotWrittenCode = "ltspice.element-not-written";
    public const string UnknownStepSourceCode = "ltspice.unknown-step-source";
    public const string UnknownMeasureVectorCode = "ltspice.unknown-measure-vector";
    public const string NeedsNgspiceCode = "ltspice.needs-ngspice";

    private static readonly string[] AnalysisCards = [".op", ".dc", ".ac", ".tran", ".noise", ".tf", ".fra"];

    /// <summary>
    /// LTspice takes names such as <c>+V</c>, <c>-15</c>, <c>$G_VDD</c> and <c>a/b</c> everywhere, also inside <c>V(...)</c>.
    /// The nets of a bus too, <c>D[3]</c>. Not a <c>$</c> at the end. Confirmed with LTspice 26.2.1.
    /// </summary>
    public bool IsNodeName(string name) => NodeName().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z0-9_+\-/.#~@!&%<>^$]*[A-Za-z0-9_+\-/.#~@!&%<>^](\[[0-9]+\])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NodeName();

    public bool ChecksParts => true;

    public IEnumerable<Diagnostic> CheckParts(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var elements = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).ToList();
        return elements.Select(e => FunctionBlocks.LTspiceProblem(e) ?? LogicElements.LTspiceProblem(e)).OfType<Diagnostic>()
            .Concat(elements.Where(e => e.Definition.VerilogA is not null).Select(e => Diagnostic.Error(NeedsNgspiceCode, $"The model of {e.Designator} is written in Verilog-A, which LTspice cannot use. Simulate it with ngspice.").For(e.Origin.Object)));
    }

    public IEnumerable<Diagnostic> Validate(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        List<Diagnostic> diagnostics = [.. CheckParts(document)];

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
            case TransferFunction tf:
                if (FindElement(document, tf.Source) is not { Definition.SpicePrefix: "V" or "I" })
                {
                    diagnostics.Add(Diagnostic.Error(UnknownTransferFunctionSourceCode, $"The input {tf.Source} of the transfer function is not a voltage or current source in this circuit."));
                }

                if (TransferFunctionProblem(document, tf) is { } problem)
                {
                    diagnostics.Add(Diagnostic.Error(UnknownTransferFunctionOutputCode, problem));
                }

                break;
            case SParameters:
                diagnostics.Add(Diagnostic.Error(UnsupportedAnalysisCode, "S-parameters need ngspice. Choose it as the simulator to run this profile."));
                break;
            case var other:
                diagnostics.Add(Diagnostic.Error(UnsupportedAnalysisCode, $"LTspice netlists cannot express {other.GetType().Name}."));
                break;
        }

        foreach (var save in document.Profile.Saves.Where(s => document.Profile.Analysis is not (TransferFunction or SParameters) && MapVector(document, s) is null))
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
            foreach (var vector in MeasurementCards.Vectors(measurement).Where(v => document.Profile.Analysis is not Noise && NetlistNames.DigitalNode(document, v) is not null))
            {
                diagnostics.Add(Diagnostic.Warning(UnknownMeasureVectorCode, $"Measurement {measurement.Name} uses the digital signal {vector}, and LTspice has only voltages. V{vector[1..]} works in both simulators."));
            }

            foreach (var vector in MeasurementCards.Vectors(measurement).Where(v => MapResult(document, v) is null))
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
        var fixedSweeps = OneValueSweeps.Of(document);
        document = fixedSweeps.Document;

        var tolerances = new ToleranceParameters(document);
        var text = new NetlistTextBuilder();
        text.Line("* " + OneLine(document.Title));

        WriteElements(document.Elements, null);
        WriteCouplings(document.Couplings);

        // Sheets used as blocks: one .subckt each, however many blocks use it.
        foreach (var subcircuit in document.Subcircuits)
        {
            List<string> parameters = [.. subcircuit.Parameters.Select(p => $"{p.Name}={p.Default}"), .. tolerances.ParametersOf(subcircuit)];
            text.Line(string.Join(' ', [".subckt", subcircuit.Name, .. subcircuit.Ports])
                + (parameters.Count == 0 ? "" : " params: " + string.Join(' ', parameters)));
            WriteElements(subcircuit.Elements, subcircuit.Sheet);
            WriteCouplings(subcircuit.Couplings);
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

        foreach (var line in AnalysisLines(document).Concat(LTspiceTolerances.Lines(document.Tolerance, tolerances)).Concat(OutputLines(document)))
        {
            text.Line(line);
        }

        if (HasSaves(document))
        {
            text.Line(SaveLine(document));
        }
        else if (!document.Subcircuits.IsEmpty && !HasSaveDirective(document) && document.Profile.Analysis is not { HasSignals: false })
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

        foreach (var line in fixedSweeps.Lines)
        {
            text.Line(line);
        }

        text.Line(".end");

        return new NetlistArtifact(text.Text, ".net", document.SourceMap.WithLines(text.Origins), diagnostics.ToList()) { Tolerance = document.Tolerance };

        void WriteCouplings(IEnumerable<NetlistCoupling> couplings)
        {
            foreach (var coupling in couplings)
            {
                text.Line(coupling.ToSpice(), coupling.Origin);
            }
        }

        void WriteElements(IEnumerable<NetlistElement> elements, ObjectId? sheet)
        {
            foreach (var element in elements.Select(e => tolerances.Apply(e, sheet)))
            {
                // LTspice's resistors have no parasitics of their own, unlike its capacitors and inductors.
                var parasitics = element.Definition.SpicePrefix.Equals("R", StringComparison.OrdinalIgnoreCase) ? Parasitics.Of(element) : null;
                var written = parasitics is null ? Parasitics.RemoveZeroParallelResistance(element) : Parasitics.Remove(element);
                var inductance = $"{Parasitics.Added}{Parasitics.SeriesInductanceParameter}_{element.Name}";
                var nodes = parasitics?.SeriesInductance is null ? element.Nodes : element.Nodes.SetItem(1, inductance);
                var line = element.Definition.Render(element.Origin.Object, element.Name, nodes, written.Properties, DialectId);

                // Value problems were reported by elaboration; only what depends on the dialect is new here.
                diagnostics.AddRange(line.Diagnostics.Where(d => d.Code == LibraryCodes.UnusedParameter));
                if ((FunctionBlocks.LTspiceProblem(element) ?? LogicElements.LTspiceProblem(element) ?? FunctionBlocks.ValueProblem(element) ?? LogicElements.ValueProblem(element)) is { } problem)
                {
                    text.Line($"* {element.Name} not written: {problem.Message}", element.Origin);
                }
                else if (line.Text is not null && FunctionBlocks.IsBlock(element.Definition))
                {
                    text.Line(FunctionBlocks.ForLTspice(element), element.Origin);
                }
                else if (line.Text is not null && LogicElements.IsLogic(element.Definition))
                {
                    text.Line(LogicElements.ForLTspice(element), element.Origin);
                }
                else if (line.Text is not null)
                {
                    text.Line(fixedSweeps.Apply(element.Origin.Object, line.Text) + tolerances.PassedBy(element, sheet), element.Origin);
                    if (parasitics?.SeriesInductance is { } series)
                    {
                        // Without Rser=0 it would have 1 mΩ.
                        text.Line($"L{inductance} {inductance} {element.Nodes[1]} {series} Rser=0", element.Origin);
                    }

                    if (parasitics?.ParallelCapacitance is { } parallel)
                    {
                        text.Line($"C{Parasitics.Added}{Parasitics.ParallelCapacitanceParameter}_{element.Name} {element.Nodes[0]} {element.Nodes[1]} {parallel}", element.Origin);
                    }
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
        return [.. AnalysisLines(document), .. OutputLines(document), .. HasSaves(document) ? new[] { SaveLine(document) } : []];
    }

    /// <summary>The analysis and its sweeps.</summary>
    private static IEnumerable<string> AnalysisLines(NetlistDocument document) =>
        (AnalysisLine(document, document.Profile.Analysis) is { } analysis ? [analysis] : Array.Empty<string>())
            .Concat(document.Profile.Sweeps.Select(s => StepLine(document, s)));

    /// <summary>The measurements and options.</summary>
    private static IEnumerable<string> OutputLines(NetlistDocument document) =>
        document.Profile.Measurements.Select(m => MeasurementCards.Write(document, m)).OfType<string>()
            .Concat(document.Profile.CompressWaveforms ? [] : [".options plotwinsize=0"])
            .Concat(document.Profile.Options.Where(o => document.Profile.CompressWaveforms || o.Key != "plotwinsize").Select(o => $".options {o.Key}={o.Value}"));

    /// <summary>A transfer function has the same three results whatever is saved.</summary>
    private static bool HasSaves(NetlistDocument document) => !document.Profile.Saves.IsEmpty && document.Profile.Analysis is not (TransferFunction or SParameters);

    private static string SaveLine(NetlistDocument document) =>
        ".save " + string.Join(' ', document.Profile.Saves.Select(s => NetlistNames.DigitalNode(document, s) is { } node ? $"V({node})" : MapVector(document, s) ?? s).Distinct(StringComparer.OrdinalIgnoreCase));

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

    private static string? AnalysisLine(NetlistDocument document, SimulationAnalysis? analysis) => analysis switch
    {
        OperatingPoint => ".op",
        DcSweep dc => $".dc {FindElement(document, dc.Source)?.Name ?? dc.Source} {Spice(dc.Start)} {Spice(dc.Stop)} {Spice(dc.Increment)}",
        Ac ac => $".ac {Frequencies(ac.Sweep, ac.Points, ac.Start, ac.Stop, ac.Frequencies)}",
        Noise noise => $".noise {MapVector(document, noise.Output) ?? noise.Output} {FindElement(document, noise.Source)?.Name ?? noise.Source} {Frequencies(noise.Sweep, noise.Points, noise.Start, noise.Stop, noise.Frequencies)}",
        TransferFunction tf => $".tf {MapVector(document, tf.Output) ?? tf.Output} {FindElement(document, tf.Source)?.Name ?? tf.Source}",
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
