using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Netlist;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// A sheet's directive as it goes into an ngspice netlist: line for line, with what Melange does itself (saving, measuring) and
/// what ngspice must not see turned into comments.
/// </summary>
internal sealed record NgspiceDirective(string Text)
{
    public ImmutableArray<string> Saves { get; init; } = [];

    public ImmutableArray<Measurement> Measurements { get; init; } = [];

    public ImmutableArray<Diagnostic> Diagnostics { get; init; } = [];

    private static readonly string[] AnalysisCards =
        [".op", ".dc", ".ac", ".tran", ".noise", ".tf", ".fra", ".sens", ".disto", ".pz", ".pss", ".sp", ".four"];

    /// <summary>LTspice's own cards that say nothing about the circuit.</summary>
    private static readonly string[] Dropped = [".backanno"];

    public static NgspiceDirective Read(RawDirective directive, SimulationProfile profile)
    {
        var lines = directive.Text.ReplaceLineEndings("\n").Split('\n');
        if (NgspiceSafety.Problem(directive.Text) is { } problem)
        {
            return new NgspiceDirective(string.Join('\n', lines.Select(Comment)))
            {
                Diagnostics = [Diagnostic.Error(NgspiceCodes.RunsCommands, $"The directive {problem}. Melange does not run it.").For(directive.Origin.Object)],
            };
        }

        var text = new List<string>();
        var saves = ImmutableArray.CreateBuilder<string>();
        var measurements = ImmutableArray.CreateBuilder<Measurement>();
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        for (var i = 0; i < lines.Length;)
        {
            // A card goes on in the lines after it that start with a plus sign.
            var count = 1;
            while (i + count < lines.Length && lines[i + count].TrimStart().StartsWith('+'))
            {
                count++;
            }

            var card = lines.AsSpan(i, count).ToArray();
            var isKept = Keep(string.Join(' ', card.Select((l, n) => n == 0 ? l.Trim() : l.Trim()[1..].Trim())));
            text.AddRange(isKept ? card : card.Select(Comment));
            i += count;
        }

        return new NgspiceDirective(string.Join('\n', text)) { Saves = saves.ToImmutable(), Measurements = measurements.ToImmutable(), Diagnostics = diagnostics.ToImmutable() };

        bool Keep(string line)
        {
            var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var card = words.Length == 0 ? "" : words[0].ToLowerInvariant();
            if (AnalysisCards.Contains(card))
            {
                Warn(NgspiceCodes.DirectiveConflict, $"'{line}' is left out: it adds an analysis next to the profile's. Set the analysis in the profile instead.");
                return false;
            }

            switch (card)
            {
                case ".end":
                    Warn(NgspiceCodes.DirectiveConflict, "'.end' in a directive is left out: it cuts off the rest of the netlist.");
                    return false;
                case ".step":
                    diagnostics.Add(Diagnostic.Error(NgspiceCodes.UnsupportedSweep, $"'{line}' cannot run in ngspice: Melange does not repeat runs for it yet.").For(directive.Origin.Object));
                    return false;
                case ".save":
                    saves.AddRange(words.Skip(1).Where(w => w.Contains('(', StringComparison.Ordinal)));
                    return false;
                case ".meas" or ".measure":
                    if (MeasurementDirective.AnalysisOf(line) is { } analysis && analysis != NameOf(profile.Analysis))
                    {
                        return false;
                    }

                    if (MeasurementDirective.Parse(line) is { } measurement)
                    {
                        measurements.Add(measurement);
                    }
                    else
                    {
                        Warn(NgspiceCodes.UnsupportedDirective, $"'{line}' is left out: with ngspice Melange measures one signal at a time, without expressions.");
                    }

                    return false;
                case ".option" or ".options" or ".opt":
                    var names = words.Skip(1).Select(w => w.Split('=')[0]).Where(w => w.Length > 0 && !NgspiceOptions.IsKnown(w) && !NgspiceOptions.IsDropped(w)).ToList();
                    foreach (var name in names)
                    {
                        Warn(NgspiceCodes.UnknownOption, NgspiceOptions.UnknownMessage(name));
                    }

                    return true;
                default:
                    return !Dropped.Contains(card);
            }
        }

        void Warn(string code, string message) => diagnostics.Add(Diagnostic.Warning(code, message).For(directive.Origin.Object));
    }

    private static string Comment(string line) => "* " + line;

    private static string? NameOf(SimulationAnalysis? analysis) => analysis switch
    {
        OperatingPoint => "op",
        DcSweep => "dc",
        Ac => "ac",
        Tran => "tran",
        Noise => "noise",
        _ => null,
    };
}
