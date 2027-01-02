using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;
using Melange.Netlist;
using static Melange.Netlist.NetlistNames;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// Writes ngspice netlists (<c>.cir</c>), to run with <c>ngbehavior=ltpsa</c>. What ngspice cannot do is an error on the part,
/// the directive or the profile; nothing is dropped silently. Melange takes the measurements itself: ngspice's own
/// <c>.meas</c> does not run when it writes a raw file, so the netlist has them as comments for <see cref="NgspiceBackend.OpenResults"/>.
/// It also repeats runs itself, see <see cref="NgspiceSteps"/>.
/// Checked with ngspice 42 and 47.
/// </summary>
/// <param name="library">Gives the library of an installed LTspice, whose models ngspice can use; it is asked anew each time, as LTspice can be installed later.</param>
public sealed partial class NgspiceDialect(Func<IModelLibrary?>? library = null) : INetlistDialect
{
    public const string DialectId = "ngspice";

    /// <summary>Starts the comment lines that define the measurements.</summary>
    internal const string MeasurementComment = "* measured by Melange: ";

    /// <summary>The points of a transient when the profile does not say how fine it has to be.</summary>
    private const int DefaultPoints = 1000;

    private const int SavesPerLine = 8;

    public string Id => DialectId;

    public bool ChecksParts => true;

    public IEnumerable<Diagnostic> CheckParts(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Elements(document).Select(NgspiceElements.Problem).OfType<Diagnostic>().Concat(JoinedOutputs(document)).Concat(NgspiceVerilogA.Problems(document)).Concat(ModelsOf(document).Diagnostics);
    }

    public IEnumerable<Diagnostic> Validate(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Validate(document, Read(document), ModelsOf(document));
    }

    /// <summary>Two outputs on a net make it unknown in ngspice, or two voltage sources in parallel.</summary>
    private static IEnumerable<Diagnostic> JoinedOutputs(NetlistDocument document) => new LogicNets(document).JoinedOutputs.Select(o =>
        Diagnostic.Error(LogicElements.JoinedOutputsCode, $"The outputs of {o.First.Designator} and {o.Second.Designator} are connected to each other, which ngspice cannot simulate.").For(o.First.Origin.Object, o.Second.Origin.Object));

    private NgspiceModels ModelsOf(NetlistDocument document) => new(document, library?.Invoke());

    private static IEnumerable<Diagnostic> Validate(NetlistDocument document, Dictionary<RawDirective, NgspiceDirective> directives, NgspiceModels models)
    {
        var profile = document.Profile;
        var diagnostics = new List<Diagnostic>();
        switch (profile.Analysis)
        {
            case null or OperatingPoint or Ac { Sweep: not AcSweepType.List } or Tran { Startup: false }:
                break;
            case Tran:
                diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnsupportedAnalysis, "ngspice cannot ramp up the supplies at the start of a transient (startup)."));
                break;
            case Ac or Noise { Sweep: AcSweepType.List }:
                diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnsupportedAnalysis, "ngspice cannot run a list of frequencies; use a sweep by decade, by octave or linear."));
                break;
            case DcSweep dc:
                if (!(FindElement(document, dc.Source) is { } swept ? IsSource(swept) : dc.IsTemperature))
                {
                    diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnknownSweepSource, $"The DC sweep source {dc.Source} is not a voltage or current source in this circuit, or temp for the temperature."));
                }

                break;
            case Noise noise:
                if (FindElement(document, noise.Source) is not { } input || !IsSource(input))
                {
                    diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnknownNoiseSource, $"The noise input {noise.Source} is not a voltage or current source in this circuit."));
                }

                if (Noise.Nets(noise.Output) is not null && MapVector(document, noise.Output) is null)
                {
                    diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnknownNoiseOutput, $"The noise output {noise.Output} does not name a net of this circuit."));
                }

                break;
            case TransferFunction tf:
                if (FindElement(document, tf.Source) is not { } driven || !IsSource(driven))
                {
                    diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnknownTransferFunctionSource, $"The input {tf.Source} of the transfer function is not a voltage or current source in this circuit."));
                }

                if (TransferFunctionProblem(document, tf) is { } problem)
                {
                    diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnknownTransferFunctionOutput, problem));
                }

                break;
            case SParameters parameters:
                diagnostics.AddRange(RfPorts.Problems(document, parameters));
                break;
            case var other:
                diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnsupportedAnalysis, $"ngspice netlists cannot express {other.GetType().Name}."));
                break;
        }

        var sweeps = SweepsOf(document, directives).ToList();
        foreach (var sweep in sweeps.Where(s => s.Kind == SweepTargetKind.Source && !(FindElement(document, s.Target) is { } swept ? IsSource(swept) : s.IsTemperature)))
        {
            diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnknownStepSource, $"The swept source {sweep.Target} is not a voltage or current source in this circuit, or temp for the temperature."));
        }

        if (sweeps.Aggregate(1.0, (runs, s) => runs * (s.RunCount ?? 1)) > NgspiceSteps.MaxCount)
        {
            diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnsupportedSweep, $"The sweeps together make more than {NgspiceSteps.MaxCount:N0} runs."));
        }

        diagnostics.AddRange(profile.Options.Keys
            .Where(o => !NgspiceOptions.IsKnown(o) && !NgspiceOptions.IsDropped(o))
            .Select(o => Diagnostic.Warning(NgspiceCodes.UnknownOption, NgspiceOptions.UnknownMessage(o))));
        diagnostics.AddRange(Elements(document).Select(NgspiceElements.Problem).OfType<Diagnostic>());
        diagnostics.AddRange(JoinedOutputs(document));
        diagnostics.AddRange(NgspiceVerilogA.Problems(document));
        diagnostics.AddRange(models.Diagnostics);
        diagnostics.AddRange(directives.Values.SelectMany(d => d.Diagnostics));

        var signals = new NgspiceSignals(document, new LogicNets(document));
        if (!HasDigitalResults(profile.Analysis) && profile.Analysis is not { HasSignals: false })
        {
            foreach (var signal in SavesOf(document, directives).Concat(MeasurementsOf(document, directives).SelectMany(MeasurementCards.Vectors)).Distinct().Where(s => signals.Find(s) is { Digital.Count: > 0, Vectors.Count: 0 }))
            {
                diagnostics.Add(Diagnostic.Warning(NgspiceCodes.NoDigitalResults, $"{signal} is a digital signal in ngspice, and those have values only in an operating point, a DC sweep and a transient."));
            }
        }

        foreach (var save in SavesOf(document, directives).Where(s => profile.Analysis is not { HasSignals: false } && signals.Find(s) is null))
        {
            diagnostics.Add(Diagnostic.Warning(NgspiceCodes.UnknownSave, $"The saved vector {save} does not name a node of this circuit or a current ngspice can give."));
        }

        if (profile.Analysis is SParameters rf)
        {
            var names = RfPorts.ResultNames(document.Elements.Count(RfPorts.IsPort), rf.Noise).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var measurement in MeasurementsOf(document, directives))
            {
                foreach (var vector in MeasurementCards.Vectors(measurement).Where(v => !Word().Matches(v).Any(w => names.Contains(w.Value)) || Word().Matches(v).Any(w => Parameter().IsMatch(w.Value) && !names.Contains(w.Value))))
                {
                    diagnostics.Add(Diagnostic.Warning(NgspiceCodes.UnknownMeasureVector, $"Measurement {measurement.Name} uses {vector}, which these S-parameters do not have. They have {string.Join(", ", names.Take(4))}{(names.Count > 4 ? " and so on" : "")}."));
                }
            }

            return diagnostics;
        }

        foreach (var measurement in MeasurementsOf(document, directives))
        {
            foreach (var vector in MeasurementCards.Vectors(measurement).Where(v => profile.Analysis is Noise ? MapResult(document, v) is null : signals.Find(v) is null))
            {
                diagnostics.Add(Diagnostic.Warning(NgspiceCodes.UnknownMeasureVector, $"Measurement {measurement.Name} uses {vector}, which {(profile.Analysis is Noise ? "is not V(onoise), V(inoise) or a part, such as V(R1)" : "does not name a node of this circuit or a current ngspice can give")}."));
            }
        }

        return diagnostics;
    }

    public NetlistArtifact Write(NetlistDocument document, NetlistWriteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var directives = Read(document);
        var models = ModelsOf(document);
        var diagnostics = new DiagnosticCollector();
        diagnostics.AddRange(Validate(document, directives, models));

        var analysis = document.Profile.Analysis;
        var measurements = MeasurementsOf(document, directives).ToList();
        var logic = new LogicNets(document);
        var signals = new NgspiceSignals(document, logic);
        var code = new CodeBlockUses(document);
        var saved = SavesOf(document, directives).ToList();
        var toSave = saved.Count == 0 || analysis is { HasSignals: false }
            ? null
            : saved.Concat(measurements.SelectMany(MeasurementCards.Vectors)).Select(signals.Find).OfType<NgspiceSignal>().ToList();
        var ammeters = toSave?.SelectMany(s => s.Ammeters).ToHashSet();
        var noiseInput = analysis is Noise noise ? FindElement(document, noise.Source) : null;

        var tolerances = new ToleranceParameters(document);
        var sweeps = diagnostics.HasErrors ? [] : SweepsOf(document, directives).ToList();
        var sweptSources = sweeps.Where(s => s.Kind == SweepTargetKind.Source).Select(s => FindElement(document, s.Target)).OfType<NetlistElement>().ToHashSet();

        // Without an operating point first, a node starts at 0 V. An ammeter's node has to start where the user's net does.
        var startsAtZero = analysis is Tran { UseInitialConditions: true };
        var behind = new List<(ObjectId? Sheet, string Node, string Added)>();

        var text = new NetlistTextBuilder();
        text.Line("* " + OneLine(document.Title));
        WriteElements(document.Elements, null);
        WriteDigitalNets(null);
        WriteCouplings(document.Couplings);
        foreach (var subcircuit in document.Subcircuits)
        {
            List<string> parameters = [.. subcircuit.Parameters.Select(p => $"{p.Name}={p.Default}"), .. tolerances.ParametersOf(subcircuit), .. code.ParameterOf(subcircuit) is { } number ? new[] { number } : []];
            text.Line(string.Join(' ', [".subckt", subcircuit.Name, .. logic.PortNames(subcircuit)])
                + (parameters.Count == 0 ? "" : " params: " + string.Join(' ', parameters)));
            WriteElements(subcircuit.Elements, subcircuit.Sheet);
            WriteDigitalNets(subcircuit.Sheet);
            WriteCouplings(subcircuit.Couplings);
            foreach (var directive in subcircuit.RawDirectives)
            {
                text.Line(models.WithoutLibraryFiles(directives[directive].Text), directive.Origin);
            }

            text.Line($".ends {subcircuit.Name}");
        }

        if (!document.GlobalNodes.IsEmpty)
        {
            text.Line(".global " + string.Join(' ', document.GlobalNodes));
        }

        foreach (var line in models.Lines)
        {
            text.Line(line);
        }

        if (AnalysisLine(document, analysis) is { } analysisLine)
        {
            text.Line(analysisLine);
        }

        foreach (var card in measurements.Select(m => MeasurementCards.Write(document, m)).OfType<string>())
        {
            text.Line(MeasurementComment + card);
        }

        if (models.Tolerance is { } tolerance && !document.Profile.Options.Keys.Contains(NgspiceOptions.Tolerance, StringComparer.OrdinalIgnoreCase)
            && !document.RawDirectives.Any(d => d.Text.Contains(NgspiceOptions.Tolerance, StringComparison.OrdinalIgnoreCase)))
        {
            text.Line($".options {NgspiceOptions.Tolerance}={tolerance}");
        }

        foreach (var (name, value) in document.Profile.Options.Where(o => NgspiceOptions.IsKnown(o.Key)))
        {
            text.Line($".options {name}={value}");
        }

        if (HasDigitalResults(analysis))
        {
            var digital = toSave?.SelectMany(s => s.Digital).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, highLevel) in logic.Nets.Where(n => digital?.Contains(n.Path) != false))
            {
                text.Line(NgspiceCommands.CommentFor(path, highLevel));
            }
        }

        foreach (var vectors in (toSave ?? []).SelectMany(s => s.Vectors).Distinct().Chunk(SavesPerLine))
        {
            text.Line(".save " + string.Join(' ', vectors));
        }

        foreach (var directive in document.RawDirectives)
        {
            text.Line(models.WithoutLibraryFiles(directives[directive].Text), directive.Origin);
        }

        // After the user's own .param lines: the last value of a parameter counts.
        foreach (var line in sweeps.SelectMany(s => StepLines(document, s)).Concat(ToleranceLines(document.Tolerance, tolerances)))
        {
            text.Line(line);
        }

        if (startsAtZero)
        {
            foreach (var (net, value) in document.RawDirectives.SelectMany(d => directives[d].InitialVoltages))
            {
                if (FindNode(document, net) is { } path && NodesBehind(path) is { Count: > 0 } added)
                {
                    text.Line(".ic " + string.Join(' ', added.Select(n => $"V({n})={value}")));
                }
            }
        }

        text.Line(".end");
        return new NetlistArtifact(text.Text, ".cir", document.SourceMap.WithLines(text.Origins), diagnostics.ToList()) 
        {
            Tolerance = document.Tolerance,
            VerilogA = [.. Elements(document).Where(e => e.Definition.VerilogA is not null).Select(e => new VerilogAUse(e.Definition.VerilogA!, e.Origin.Object, e.Designator, e.Nodes.Length))],
            CodeBlocks = code.All,
        };

        // The ammeters' nodes a net leads to, also inside blocks.
        List<string> NodesBehind(string path)
        {
            var names = path.Split(SourceMap.PathSeparator);
            ObjectId? sheet = null;
            foreach (var name in names.SkipLast(1))
            {
                if (ElementsOf(sheet).FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.BlockSheet is not { } inside)
                {
                    return [];
                }

                sheet = inside;
            }

            return [.. From(sheet, names[^1], string.Concat(names.SkipLast(1).Select(n => n + ".")))];

            IEnumerable<string> From(ObjectId? sheet, string node, string prefix) =>
                behind.Where(b => b.Sheet == sheet && b.Node == node).Select(b => prefix + b.Added)
                    .Concat(ElementsOf(sheet).Where(e => e.BlockSheet is not null).SelectMany(e =>
                        document.Subcircuits.First(s => s.Sheet == e.BlockSheet).Ports.Where((_, i) => i < e.Nodes.Length && e.Nodes[i] == node).Distinct()
                            .SelectMany(port => From(e.BlockSheet, port, $"{prefix}{e.Name}."))));

            IEnumerable<NetlistElement> ElementsOf(ObjectId? sheet) => sheet is null ? document.Elements : document.Subcircuits.First(s => s.Sheet == sheet).Elements;
        }

        void WriteDigitalNets(ObjectId? sheet)
        {
            foreach (var line in logic.NgspiceLines(sheet))
            {
                text.Line(line);
            }
        }

        void WriteCouplings(IEnumerable<NetlistCoupling> couplings)
        {
            foreach (var coupling in couplings)
            {
                foreach (var line in coupling.ToSpicePairs())
                {
                    text.Line(line, coupling.Origin);
                }
            }
        }

        void WriteElements(IEnumerable<NetlistElement> elements, ObjectId? sheet)
        {
            foreach (var element in elements)
            {
                WriteElement(element, sheet);
            }
        }

        void WriteElement(NetlistElement element, ObjectId? sheet)
        {
            var problem = NgspiceElements.Problem(element);
            var adapted = NgspiceElements.Adapt(tolerances.Apply(element, sheet));
            var parasitics = Parasitics.Of(adapted);

            // ngspice counts the ports in every analysis, so a port is one only for S-parameters and else a source with its impedance in series.
            var portImpedance = analysis is SParameters ? null : RfPorts.ImpedanceOf(element);
            var line = adapted.Definition.Render(element.Origin.Object, element.Name, element.Nodes, Parasitics.Remove(adapted).Properties, portImpedance is null ? DialectId : null);
            diagnostics.AddRange(line.Diagnostics.Where(d => d.Code == LibraryCodes.UnusedParameter && !RfPorts.IsPort(element)));
            if (line.Text is null || problem is not null)
            {
                // Never drop a part silently: mark the gap in the text and make the artifact an error.
                text.Line($"* {element.Name} not written: {problem?.Message ?? string.Join(" ", line.Diagnostics.Select(d => d.Message))}".ReplaceLineEndings(" "), element.Origin);
                if (problem is null)
                {
                    diagnostics.Add(Diagnostic.Error(NgspiceCodes.ElementNotWritten, $"{element.Designator} could not be written to the netlist.").For(element.Origin.Object));
                }

                return;
            }

            if (FunctionBlocks.IsBlock(element.Definition))
            {
                text.Line(FunctionBlocks.ValueProblem(element) is { } wrong ? $"* {element.Name} not written: {wrong.Message}" : FunctionBlocks.ForNgspice(element), element.Origin);
                return;
            }

            if (LogicElements.IsLogic(element.Definition))
            {
                text.Line(LogicElements.ValueProblem(element) is { } wrong ? $"* {element.Name} not written: {wrong.Message}" : LogicElements.ForNgspice(element, logic, code), element.Origin);
                return;
            }

            // The line is the name, the nodes, and the rest.
            var words = line.Text.Split(' ');
            if (element.BlockSheet is not null)
            {
                for (var i = 0; i < element.Nodes.Length && i + 1 < words.Length; i++)
                {
                    words[i + 1] = logic.NameOf(element, i);
                }
            }

            if (models.InnerNameOf(element) is { } inner && 1 + element.Nodes.Length < words.Length)
            {
                words[1 + element.Nodes.Length] = inner;
            }

            var extra = new List<string>();
            var isResistor = element.Definition.SpicePrefix.Equals("R", StringComparison.OrdinalIgnoreCase);
            if (isResistor)
            {
                // Before the ammeter: as in LTspice, the current of a resistor is that through its resistance.
                AddParallel();
            }

            if (analysis is not { HasSignals: false })
            {
                foreach (var (i, kind) in signals.AmmetersOf(element).Index())
                {
                    // The word after the nodes is a model or a value.
                    if (kind is not null && i + 2 < words.Length && element.Nodes.Contains(words[i + 1]) && ammeters?.Contains((element.Origin.Object, kind)) != false)
                    {
                        var node = NgspiceSignals.AmmeterNode(kind, element.Name);
                        extra.Add($"{NgspiceSignals.AmmeterName(kind, element.Name)} {words[i + 1]} {node} 0");
                        behind.Add((sheet, words[i + 1], node));
                        words[i + 1] = node;
                    }
                }
            }

            if (!isResistor)
            {
                AddParallel();
            }

            // A capacitor starts at the voltage of its nodes, so those in front of it have to start where the net does. An inductor
            // keeps its first end, which a coupling refers to.
            if (element.Definition.SpicePrefix.Equals("C", StringComparison.OrdinalIgnoreCase))
            {
                AddSeries('R', Parasitics.SeriesResistanceParameter, parasitics.SeriesResistance, end: 1);
                AddSeries('L', Parasitics.SeriesInductanceParameter, parasitics.SeriesInductance, end: 1);
            }
            else
            {
                AddSeries('R', Parasitics.SeriesResistanceParameter, parasitics.SeriesResistance, end: 2);
                AddSeries('L', Parasitics.SeriesInductanceParameter, parasitics.SeriesInductance, end: 2);
            }

            AddSeries('R', RfPorts.ImpedanceParameter, portImpedance, end: 2);
            if (element.Definition.VerilogA is { } verilog)
            {
                var (rest, modelLine) = NgspiceVerilogA.Lines(adapted, verilog);
                words = [.. words[..(1 + element.Nodes.Length)], rest];
                if (modelLine is not null)
                {
                    extra.Add(modelLine);
                }
            }

            var statement = string.Join(' ', words) + tolerances.PassedBy(element, sheet) + code.PassedBy(element);
            if (sheet is null && sweptSources.Contains(element))
            {
                statement = SourceLine.WithDcValue(statement, $"{{{SourceParameter(element)}}}");
            }

            text.Line(element == noiseInput && !HasAc().IsMatch(string.Join(" ", words.Skip(3))) ? statement + " AC 1" : statement, element.Origin);
            foreach (var added in extra)
            {
                text.Line(added, element.Origin);
            }

            void AddParallel()
            {
                if (parasitics.ParallelResistance is { } resistance)
                {
                    extra.Add($"R{Parasitics.Added}{Parasitics.ParallelResistanceParameter}_{element.Name} {words[1]} {words[2]} {resistance} noisy=0");
                }

                if (parasitics.ParallelCapacitance is { } capacitance)
                {
                    extra.Add($"C{Parasitics.Added}{Parasitics.ParallelCapacitanceParameter}_{element.Name} {words[1]} {words[2]} {capacitance}");
                }
            }

            // Puts one between the part and the node at an end of it.
            void AddSeries(char letter, string kind, string? value, int end)
            {
                if (value is null)
                {
                    return;
                }

                var node = $"{Parasitics.Added}{kind}_{element.Name}";
                var (first, second) = end == 1 ? (words[1], node) : (node, words[2]);

                // LTspice's parasitic resistances make no noise, and neither does that of a source.
                extra.Add($"{letter}{node} {first} {second} {value}{(letter == 'R' ? " noisy=0" : "")}");
                if (end == 1)
                {
                    behind.Add((sheet, element.Nodes[0], node));
                }

                words[end] = node;
            }
        }
    }

    /// <summary>The names in an expression.</summary>
    [GeneratedRegex(@"[A-Za-z]\w*")]
    private static partial Regex Word();

    /// <summary>The name of an S-, Y- or Z-parameter.</summary>
    [GeneratedRegex(@"\A[SYZ]\d+(_\d+)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    private static IEnumerable<NetlistElement> Elements(NetlistDocument document) =>
        document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements));

    private static Dictionary<RawDirective, NgspiceDirective> Read(NetlistDocument document) =>
        document.RawDirectives.Concat(document.Subcircuits.SelectMany(s => s.RawDirectives)).Distinct().ToDictionary(d => d, d => NgspiceDirective.Read(d, document.Profile));

    private static IEnumerable<string> SavesOf(NetlistDocument document, Dictionary<RawDirective, NgspiceDirective> directives) =>
        document.Profile.Saves.Concat(directives.Values.SelectMany(d => d.Saves));

    private static IEnumerable<Measurement> MeasurementsOf(NetlistDocument document, Dictionary<RawDirective, NgspiceDirective> directives) =>
        document.Profile.Measurements.Concat(directives.Values.SelectMany(d => d.Measurements));

    private static IEnumerable<ParameterSweep> SweepsOf(NetlistDocument document, Dictionary<RawDirective, NgspiceDirective> directives) =>
        document.Profile.Sweeps.Concat(directives.Values.SelectMany(d => d.Sweeps));

    /// <summary>The parameter that has the present value of a swept source.</summary>
    private static string SourceParameter(NetlistElement source) => "melange_step_" + source.Name;

    private static IEnumerable<string> StepLines(NetlistDocument document, ParameterSweep sweep)
    {
        var source = sweep.Kind == SweepTargetKind.Source ? FindElement(document, sweep.Target) : null;
        var (name, start) = source is not null ? (source.Name, $".param {SourceParameter(source)}=")
            : sweep.IsTemperature ? (DcSweep.Temperature, ".temp ")
            : (sweep.Target, $".param {sweep.Target}=");
        List<double> values = [.. sweep.RunValues()];
        return values.Count == 0 ? [] : NgspiceSteps.Stepped(name, start, values);
    }

    private static IEnumerable<string> ToleranceLines(ToleranceRuns? runs, ToleranceParameters parameters) => runs is null ? []
        : NgspiceSteps.Stepped(ToleranceRuns.RunParameter, $".param {ToleranceRuns.RunParameter}=", [.. Enumerable.Range(0, runs.Count).Select(i => (double)i)])
            .Concat(parameters.Values.SelectMany(p => NgspiceSteps.Varied($".param {p.Name}=", p.Deviations)));

    /// <summary>Whether digital signals have values to show: what changes is a frequency in the others. Without an analysis, a directive has one.</summary>
    private static bool HasDigitalResults(SimulationAnalysis? analysis) => analysis is null or OperatingPoint or DcSweep or Tran;

    private static bool IsSource(NetlistElement element) => element.Definition.SpicePrefix.ToUpperInvariant() is "V" or "I";

    private static string? AnalysisLine(NetlistDocument document, SimulationAnalysis? analysis) => analysis switch
    {
        OperatingPoint => ".op",
        DcSweep dc => $".dc {FindElement(document, dc.Source)?.Name ?? dc.Source} {Spice(dc.Start)} {Spice(dc.Stop)} {Spice(dc.Increment)}",
        Ac ac => $".ac {Frequencies(ac.Sweep, ac.Points, ac.Start, ac.Stop)}",

        // The 1 at the end asks for what each part adds.
        Noise noise => $".noise {MapVector(document, noise.Output) ?? noise.Output} {FindElement(document, noise.Source)?.Name ?? noise.Source} {Frequencies(noise.Sweep, noise.Points, noise.Start, noise.Stop)} 1",
        TransferFunction tf => $".tf {NodePathsIn(MapVector(document, tf.Output) ?? tf.Output)} {FindElement(document, tf.Source)?.Name ?? tf.Source}",
        SParameters sp => $".sp {Frequencies(sp.Sweep, sp.Points, sp.Start, sp.Stop)}{(sp.Noise ? " 1" : "")}",
        Tran tran => TranLine(tran),
        _ => null,
    };

    /// <summary><c>.tran &lt;tstep&gt; &lt;tstop&gt; [&lt;tstart&gt; [&lt;tmax&gt;]] [uic]</c>; unlike LTspice, ngspice needs a step above 0.</summary>
    private static string TranLine(Tran tran)
    {
        var step = tran.Step?.Value ?? tran.MaxStep?.Value ?? ((tran.Stop.Value - (tran.Start?.Value ?? 0)) / DefaultPoints);
        List<string> parts = [".tran", Spice(step), Spice(tran.Stop.Value)];
        if (tran.Start is not null || tran.MaxStep is not null)
        {
            parts.Add(Spice(tran.Start?.Value ?? 0));
        }

        if (tran.MaxStep is { } maxStep)
        {
            parts.Add(Spice(maxStep.Value));
        }

        if (tran.UseInitialConditions)
        {
            parts.Add("uic");
        }

        return string.Join(' ', parts);
    }

    private static string Frequencies(AcSweepType sweep, int points, Frequency start, Frequency stop)
    {
        var type = sweep switch
        {
            AcSweepType.Decade => "dec",
            AcSweepType.Octave => "oct",
            _ => "lin",
        };
        return $"{type} {points.ToString(CultureInfo.InvariantCulture)} {Spice(start.Value)} {Spice(stop.Value)}";
    }

    /// <summary>A voltage with the names of nets in blocks as ngspice writes them: <c>V(x1.out)</c>.</summary>
    private static string NodePathsIn(string vector) => vector.Contains(SourceMap.PathSeparator, StringComparison.Ordinal) ? $"V({NgspiceSignals.NodePath(vector[2..^1])})" : vector;

    private static string Spice(double value) => EngineeringNotation.FormatSpice(value);

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");

    [GeneratedRegex(@"\bAC\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HasAc();
}
