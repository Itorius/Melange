using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core.Units;

namespace Melange.IO.Import;

/// <summary>
/// Sorts the directives of an LTspice schematic: analyses, with the sweeps and measurements a profile can hold,
/// become profiles; every other line is handed back to stay on the sheet. LTspice repeats whichever analysis runs
/// for each <c>.step</c>, so every profile gets the sweeps; a measurement goes to the profiles of its analysis.
/// </summary>
internal sealed partial class AscDirectives
{
    private readonly List<(SimulationAnalysis Analysis, ImmutableArray<ParameterSweep> Sweeps, bool Active)> _analyses = [];
    private readonly Dictionary<string, string> _parameters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string, int, string, bool> _report;
    private readonly bool _isBlock;

    /// <param name="directives">Each directive text with its line in the file.</param>
    /// <param name="report">Takes a code, the line, a message and whether it changes what is simulated.</param>
    /// <param name="isBlock">The schematic is used as a block, so its analyses, for running it on its own, stay on the sheet as comments.</param>
    public AscDirectives(IEnumerable<(int Line, string Text)> directives, Action<string, int, string, bool> report, bool isBlock)
    {
        _isBlock = isBlock;
        _report = report;
        foreach (var line in directives.SelectMany(d => Lines(d.Text)).Where(l => Card(l) is ".param" or ".params"))
        {
            foreach (Match match in ParameterPattern().Matches(line))
            {
                _parameters.TryAdd(match.Groups[1].Value, match.Groups[2].Value);
            }
        }
    }

    /// <summary>
    /// Takes the analyses out of a directive. What is left stays a directive; analyses Melange cannot run come back
    /// as a comment, since as a directive they would get in the way of the profile's own analysis.
    /// </summary>
    public (string Directive, string Comment) TakeAnalyses(int line, string text)
    {
        var kept = new List<string>();
        var comments = new List<string>();
        foreach (var item in Lines(text))
        {
            var card = Card(item);
            if (card == ".end")
            {
                continue;
            }

            if (_isBlock && (AnalysisDirective.IsAnalysisCard(item) || IsUnsupportedAnalysis(card)))
            {
                _report(AscImporter.AnalysisCode, line, $"'{item.Trim()}' is for running this sheet on its own; it stays on the sheet as a comment.", false);
                comments.Add(item);
            }
            else if (AnalysisDirective.IsAnalysisCard(item))
            {
                if (Analysis(line, item, out var sweeps) is { } analysis)
                {
                    _analyses.Add((analysis, sweeps, true));
                }
                else
                {
                    comments.Add(item);
                }
            }
            else if (IsUnsupportedAnalysis(card))
            {
                _report(AscImporter.AnalysisCode, line, $"Melange cannot run {card} yet; the line stays on the sheet as a comment.", true);
                comments.Add(item);
            }
            else if (card.StartsWith(".opt", StringComparison.Ordinal) && PlotWindow().IsMatch(item))
            {
                // Profiles set this themselves, and turn the lossy compression off unless told otherwise.
                var rest = PlotWindow().Replace(item, "").TrimEnd();
                if (rest.Contains(' ', StringComparison.Ordinal))
                {
                    kept.Add(rest);
                }
            }
            else
            {
                kept.Add(item);
            }
        }

        return (string.Join('\n', kept).Trim('\n'), string.Join('\n', comments));
    }

    /// <summary>
    /// Whether a comment is an analysis that was switched off, which LTspice keeps as a comment (<c>;ac dec 10 1 1Meg</c>)
    /// when another one is chosen; it becomes a profile of its own.
    /// </summary>
    public bool TakeInactiveAnalysis(string comment)
    {
        var text = comment.Trim();
        if (_isBlock || text.Contains('\n', StringComparison.Ordinal))
        {
            return false;
        }

        // LTspice drops the dot. A note that happens to start with such a word does not read as an analysis.
        var card = "." + text.TrimStart('.');
        if (!AnalysisDirective.IsAnalysisCard(card) || AnalysisDirective.Parse(card, out var sweeps, out _) is not { } analysis || ErrorOf(analysis, sweeps) is not null)
        {
            return false;
        }

        _analyses.Add((analysis, sweeps, false));
        return true;
    }

    /// <summary>The profiles, those that were active in LTspice first, without measurements yet and with no sweeps but those of a nested DC sweep.</summary>
    public ImmutableList<SimulationProfile> Profiles()
    {
        var profiles = ImmutableList.CreateBuilder<SimulationProfile>();
        foreach (var (analysis, sweeps, _) in _analyses.OrderBy(a => a.Active ? 0 : 1))
        {
            var name = AnalysisDirective.DefaultProfileName(analysis);
            var unique = name;
            for (var n = 2; profiles.Exists(p => p.Name == unique); n++)
            {
                unique = $"{name} {n.ToString(CultureInfo.InvariantCulture)}";
            }

            profiles.Add(new SimulationProfile(unique, analysis) { Sweeps = sweeps });
        }

        return profiles.ToImmutable();
    }

    /// <summary>Moves the sweeps and measurements of a directive that a profile can hold to the profiles; returns the lines left.</summary>
    public static string TakeSweepsAndMeasurements(string text, ref ImmutableList<SimulationProfile> profiles)
    {
        if (profiles.IsEmpty)
        {
            return text;
        }

        var kept = new List<string>();
        foreach (var item in Lines(text))
        {
            Func<SimulationProfile, SimulationProfile?>? change = null;
            if (SweepDirective.Parse(item) is { } sweep)
            {
                change = p => p with { Sweeps = p.Sweeps.Add(sweep) };
            }
            else if (MeasurementDirective.Parse(item) is { } measurement)
            {
                var analysis = MeasurementDirective.AnalysisOf(item);
                change = p => analysis is null || analysis == CardOf(p.Analysis) ? p with { Measurements = p.Measurements.Add(measurement) } : null;
            }

            // All or nothing: a line that one of the profiles cannot take stays a directive, which works for every profile.
            var changed = change is null ? [] : profiles.Select(change).ToList();
            if (changed.All(p => p is null) || changed.Any(p => p?.Validate().Any(d => d.IsError) == true))
            {
                kept.Add(item);
                continue;
            }

            profiles = [.. profiles.Zip(changed, (before, after) => after ?? before)];
        }

        return string.Join('\n', kept).Trim('\n');
    }

    private SimulationAnalysis? Analysis(int line, string text, out ImmutableArray<ParameterSweep> sweeps)
    {
        var card = BracedName().Replace(text, m =>
        {
            if (!_parameters.TryGetValue(m.Groups[1].Value, out var value))
            {
                return m.Value;
            }

            _report(AscImporter.AnalysisCode, line, $"'{text}' uses the parameter {m.Groups[1].Value}; the profile has its value, {value}, and does not follow the parameter.", false);
            return value;
        });
        var tokens = card.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).ToList();
        switch (tokens[0].ToLowerInvariant())
        {
            case ".op":
                card = ".op";
                break;
            case ".tran":
                // steady, nodiscard, step: profiles have no setting for these.
                var modifiers = tokens.Skip(1).Where(t => char.IsAsciiLetter(t[0]) && t.ToLowerInvariant() is not ("uic" or "startup")).ToList();
                if (modifiers.Count > 0)
                {
                    _report(AscImporter.AnalysisCode, line, $"'{text}': {string.Join(", ", modifiers)} is not supported, so the profile runs without it.", true);
                    card = string.Join(' ', tokens.Where(t => !modifiers.Contains(t)));
                }

                break;
            case ".dc" when tokens.Count == 4 && Number(tokens[2]) is { } start && Number(tokens[3]) is { } stop && start != stop:
                card = $"{card} {EngineeringNotation.FormatSpice((stop - start) / 100)}";
                _report(AscImporter.AnalysisCode, line, $"'{text}' has no increment; the profile uses 100 steps.", false);
                break;
        }

        var analysis = AnalysisDirective.Parse(card, out sweeps, out var reason);
        if (analysis is not null && ErrorOf(analysis, sweeps) is { } error)
        {
            (analysis, reason) = (null, error);
        }

        if (analysis is null)
        {
            _report(AscImporter.AnalysisCode, line, $"'{text}' could not become a profile: {reason} The line stays on the sheet as a comment.", true);
        }

        return analysis;
    }

    private static string? ErrorOf(SimulationAnalysis analysis, ImmutableArray<ParameterSweep> sweeps) =>
        new SimulationProfile(AnalysisDirective.DefaultProfileName(analysis), analysis) { Sweeps = sweeps }.Validate().FirstOrDefault(d => d.IsError)?.Message;

    private static double? Number(string text) => EngineeringNotation.TryParseNumber(text, ScaleRules.Spice, out var value, out _) ? value : null;

    private static string CardOf(SimulationAnalysis analysis) => analysis switch
    {
        Tran => "tran",
        Ac => "ac",
        DcSweep => "dc",
        Noise => "noise",
        _ => "op",
    };

    private static bool IsUnsupportedAnalysis(string card) => card is ".tf" or ".fra" or ".pss";

    private static string Card(string line) => line.TrimStart().Split([' ', '\t'], 2)[0].ToLowerInvariant();

    /// <summary>The lines of a directive, with continuation lines (<c>+</c>) of the cards read here joined to their first line.</summary>
    private static List<string> Lines(string text)
    {
        var lines = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith('+') && lines.Count > 0 &&
                (AnalysisDirective.IsAnalysisCard(lines[^1]) || SweepDirective.IsSweepCard(lines[^1]) || MeasurementDirective.IsMeasurementCard(lines[^1])))
            {
                lines[^1] += " " + line.TrimStart()[1..].Trim();
            }
            else
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    [GeneratedRegex(@"\{\s*(\w+)\s*\}")]
    private static partial Regex BracedName();

    // name=number, not the start of an expression.
    [GeneratedRegex(@"(\w+)\s*=\s*([+-]?[\d.][\w.+-]*)(?=\s*(?:$|,|\w+\s*=))")]
    private static partial Regex ParameterPattern();

    [GeneratedRegex(@"\s*\bplotwinsize\s*=\s*\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlotWindow();
}
