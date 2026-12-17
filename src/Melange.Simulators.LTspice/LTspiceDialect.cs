using System.Globalization;
using Melange.Analysis;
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
public sealed class LTspiceDialect : INetlistDialect
{
    public const string DialectId = "ltspice";

    public string Id => DialectId;

    public const string UnsupportedAnalysisCode = "ltspice.unsupported-analysis";
    public const string UnknownSweepSourceCode = "ltspice.unknown-sweep-source";
    public const string UnknownSaveCode = "ltspice.unknown-save";
    public const string DirectiveConflictCode = "ltspice.directive-conflict";
    public const string ElementNotWrittenCode = "ltspice.element-not-written";

    private static readonly string[] AnalysisCards = [".op", ".dc", ".ac", ".tran", ".noise", ".tf", ".fra"];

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
                if (FindElement(document, dc.Source) is not { Definition.SpicePrefix: "V" or "I" })
                {
                    diagnostics.Add(Diagnostic.Error(UnknownSweepSourceCode, $"The DC sweep source {dc.Source} is not a voltage or current source in this circuit."));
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

        foreach (var directive in document.RawDirectives)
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

        var text = new NetlistTextBuilder();
        text.Line("* " + OneLine(document.Title));

        foreach (var element in document.Elements)
        {
            var line = element.Definition.Render(element.Origin.Object, element.Name, element.Nodes, element.Properties, DialectId);

            // Value problems were reported by elaboration; only what depends on the dialect is new here.
            diagnostics.AddRange(line.Diagnostics.Where(d => d.Code == LibraryCodes.UnusedParameter));
            if (line.Text is not null)
            {
                text.Line(line.Text, element.Origin);
            }
            else
            {
                // Never drop a part silently: mark the gap in the text and make the artifact an error.
                text.Line($"* {element.Name} not written: {string.Join(" ", line.Diagnostics.Select(d => d.Message))}".ReplaceLineEndings(" "), element.Origin);
                diagnostics.Add(Diagnostic.Error(ElementNotWrittenCode, $"{element.Designator} could not be written to the netlist.").For(element.Origin.Object));
            }
        }

        if (AnalysisLine(document, document.Profile.Analysis) is { } analysis)
        {
            text.Line(analysis);
        }

        if (!document.Profile.CompressWaveforms)
        {
            text.Line(".options plotwinsize=0");
        }

        foreach (var (name, value) in document.Profile.Options.Where(o => document.Profile.CompressWaveforms || o.Key != "plotwinsize"))
        {
            text.Line($".options {name}={value}");
        }

        if (!document.Profile.Saves.IsEmpty)
        {
            text.Line(".save " + string.Join(' ', document.Profile.Saves.Select(s => MapVector(document, s) ?? s)));
        }

        foreach (var directive in document.RawDirectives)
        {
            text.Line(directive.Text, directive.Origin);
        }

        text.Line(".end");

        return new NetlistArtifact(text.Text, ".net", document.SourceMap.WithLines(text.Origins), diagnostics.ToList());
    }

    /// <summary>The element a user name refers to: its netlist name or its designator.</summary>
    private static NetlistElement? FindElement(NetlistDocument document, string name) =>
        document.Elements.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? document.Elements.FirstOrDefault(e => string.Equals(e.Designator, name, StringComparison.OrdinalIgnoreCase));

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
            return FindElement(document, arguments[0].Trim()) is { } element ? $"I({element.Name})" : null;
        }

        return vector;
    }

    private static string? AnalysisLine(NetlistDocument document, SimulationAnalysis? analysis) => analysis switch
    {
        OperatingPoint => ".op",
        DcSweep dc => $".dc {FindElement(document, dc.Source)?.Name ?? dc.Source} {Spice(dc.Start)} {Spice(dc.Stop)} {Spice(dc.Increment)}",
        Ac ac => $".ac {Sweep(ac.Sweep)} {ac.Points.ToString(CultureInfo.InvariantCulture)} {Spice(ac.Start.Value)} {Spice(ac.Stop.Value)}",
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

        return ".tran " + string.Join(' ', parts);
    }

    private static string Sweep(AcSweepType sweep) => sweep switch
    {
        AcSweepType.Decade => "dec",
        AcSweepType.Octave => "oct",
        _ => "lin",
    };

    private static string Spice(double value) => EngineeringNotation.FormatSpice(value);

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");
}
