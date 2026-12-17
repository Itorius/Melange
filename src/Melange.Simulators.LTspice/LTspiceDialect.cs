using System.Globalization;
using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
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

    public IEnumerable<Diagnostic> Validate(NetlistDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        // Every analysis and element kind the IR can hold today is supported; element values are
        // checked when they are rendered with LTspice's templates.
        return document.Profile.Analysis switch
        {
            OperatingPoint or DcSweep or Ac or Tran => [],
            var other => [Diagnostic.Error("ltspice.unsupported-analysis", $"LTspice netlists cannot express {other?.GetType().Name ?? "a missing analysis"}.")],
        };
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
            diagnostics.AddRange(line.Diagnostics);
            if (line.Text is not null)
            {
                text.Line(line.Text, element.Origin);
            }
        }

        if (AnalysisLine(document.Profile.Analysis) is { } analysis)
        {
            text.Line(analysis);
        }

        if (!document.Profile.CompressWaveforms)
        {
            text.Line(".options plotwinsize=0");
        }

        foreach (var (name, value) in document.Profile.Options.Where(o => !(o.Key == "plotwinsize")))
        {
            text.Line($".options {name}={value}");
        }

        if (!document.Profile.Saves.IsEmpty)
        {
            text.Line(".save " + string.Join(' ', document.Profile.Saves));
        }

        foreach (var directive in document.RawDirectives)
        {
            text.Line(directive.Text, directive.Origin);
        }

        text.Line(".end");

        return new NetlistArtifact(text.Text, ".net", document.SourceMap.WithLines(text.Origins), diagnostics.ToList());
    }

    private static string? AnalysisLine(SimulationAnalysis? analysis) => analysis switch
    {
        OperatingPoint => ".op",
        DcSweep dc => $".dc {dc.Source} {Spice(dc.Start)} {Spice(dc.Stop)} {Spice(dc.Increment)}",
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
