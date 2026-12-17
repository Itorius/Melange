using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Results.LTspice;

/// <summary>A <c>.meas</c> result. <see cref="Step"/> is set for stepped runs; <see cref="Value"/> is null when it failed.</summary>
public sealed record Measurement(string Name, int? Step, double? Value, string Text)
{
    public bool Failed => Value is null;
}

/// <summary>A message from the log; <see cref="File"/> and <see cref="Line"/> are set for located errors.</summary>
public sealed record LogMessage(string Text, bool IsError, string? File = null, int? Line = null);

/// <summary>What an LTspice <c>.log</c> says about a run.</summary>
public sealed record LTspiceLog(
    IReadOnlyList<LogMessage> Messages,
    IReadOnlyList<IReadOnlyDictionary<string, double>> Steps,
    IReadOnlyList<Measurement> Measurements,
    TimeSpan? Elapsed)
{
    /// <summary>The log ends with the run time, which LTspice writes only when the run finished.</summary>
    public bool Finished => Elapsed is not null;

    public IEnumerable<LogMessage> Errors => Messages.Where(m => m.IsError);

    public IEnumerable<LogMessage> Warnings => Messages.Where(m => !m.IsError);
}

/// <summary>
/// Reads LTspice logs: UTF-8 in LTspice 24 and later, UTF-16LE in older versions (detected).
/// Recognises located errors (<c>file.net(3): message</c>), error and warning lines, <c>.step</c>
/// parameter values, <c>.meas</c> results (single, stepped tables and failures) and the run time.
/// </summary>
public static partial class LTspiceLogReader
{
    public static LTspiceLog Read(string path) => Parse(Decode(File.ReadAllBytes(path)));

    /// <summary>Decodes log bytes: by BOM, else UTF-16LE when most odd bytes are zero, else UTF-8.</summary>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes is [0xFF, 0xFE, ..])
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        var zeroOdd = 0;
        for (var i = 1; i < bytes.Length; i += 2)
        {
            zeroOdd += bytes[i] == 0 ? 1 : 0;
        }

        return bytes.Length >= 2 && zeroOdd * 2 > bytes.Length / 2 ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);
    }

    public static LTspiceLog Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var messages = new List<LogMessage>();
        var steps = new List<IReadOnlyDictionary<string, double>>();
        var measurements = new List<Measurement>();
        TimeSpan? elapsed = null;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            Match match;
            if ((match = Located().Match(line)).Success)
            {
                var message = match.Groups["message"].Value.Trim();
                messages.Add(new LogMessage(message, !message.StartsWith("Warning", StringComparison.OrdinalIgnoreCase), match.Groups["file"].Value, int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture)));
            }
            else if (line.StartsWith("Error", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Fatal", StringComparison.OrdinalIgnoreCase) ||
                     AbortMarkers.Any(m => line.Contains(m, StringComparison.OrdinalIgnoreCase)))
            {
                messages.Add(new LogMessage(line, true));
            }
            else if (line.StartsWith("Warning", StringComparison.OrdinalIgnoreCase))
            {
                messages.Add(new LogMessage(line, false));
            }
            else if (line.StartsWith(".step ", StringComparison.OrdinalIgnoreCase))
            {
                steps.Add(ParseStep(line[6..]));
            }
            else if ((match = Failed().Match(line)).Success)
            {
                measurements.Add(new Measurement(match.Groups["name"].Value, null, null, line));
            }
            else if ((match = StepTable().Match(line)).Success)
            {
                i = ParseTable(lines, i, match.Groups["name"].Value, measurements);
            }
            else if ((match = Single().Match(line)).Success)
            {
                var value = match.Groups["at"].Success ? match.Groups["at"].Value : match.Groups["value"].Value;
                measurements.Add(new Measurement(match.Groups["name"].Value, null, Number(value), line));
            }
            else if ((match = Elapsed().Match(line)).Success && Number(match.Groups["seconds"].Value) is { } seconds)
            {
                elapsed = TimeSpan.FromSeconds(seconds);
            }
        }

        return new LTspiceLog(messages, steps, measurements, elapsed);
    }

    /// <summary>Whether one log line is an error, a warning, or neither (null), by the same rules as <see cref="Parse"/>.</summary>
    public static bool? Classify(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var messages = Parse(line).Messages;
        return messages.Count == 0 ? null : messages[0].IsError;
    }

    /// <summary>The dataset with each plot's steps labelled with the log's <c>.step</c> values, when the counts match.</summary>
    public static Dataset WithStepParameters(Dataset dataset, LTspiceLog log)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(log);
        var plots = dataset.Plots.Select(plot => plot.IsStepped && plot.Steps.Count == log.Steps.Count
            ? new Plot(plot.Name, plot.Kind, plot.Scale, plot.Vectors, [.. plot.Steps.Select((s, i) => s with { Parameters = log.Steps[i] })], plot.IsComplex, plot.IsLogScale)
            : plot).ToList();
        return new Dataset(dataset.Path, dataset.Title, plots, () => dataset.DataReads, dataset);
    }

    // Messages with which LTspice gives up on a run without an "Error" prefix.
    private static readonly string[] AbortMarkers =
    [
        "time step too small", "singular matrix", "simulation aborted", "iteration limit reached",
        "failed to converge", "convergence failed", "analysis failed",
    ];

    private static Dictionary<string, double> ParseStep(string text)
    {
        var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && Number(part[(eq + 1)..]) is { } value)
            {
                values[part[..eq]] = value;
            }
        }

        return values;
    }

    /// <summary>"Measurement: name", a column header, then "step value ..." rows until a blank line.</summary>
    private static int ParseTable(string[] lines, int start, string name, List<Measurement> measurements)
    {
        var i = start + 2;
        for (; i < lines.Length && lines[i].Trim().Length > 0; i++)
        {
            var columns = lines[i].Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length >= 2 && int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var step))
            {
                measurements.Add(new Measurement(name, step, Number(columns[1]), lines[i].Trim()));
            }
        }

        return i;
    }

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    // The last "(digits):" in the line, so paths with parentheses ("Draft1 (2).net") still match.
    [GeneratedRegex(@"^(?<file>.+\.\w+)\((?<line>\d+)\):\s*(?<message>.+)$")]
    private static partial Regex Located();

    [GeneratedRegex("^Measurement \"(?<name>[^\"]+)\" FAIL'ed", RegexOptions.IgnoreCase)]
    private static partial Regex Failed();

    [GeneratedRegex(@"^Measurement:\s*(?<name>\S+)$", RegexOptions.IgnoreCase)]
    private static partial Regex StepTable();

    // "vmax: MAX(V(out))=0.99 FROM 0 TO 5e-4" or "t50: V(out)=0.5 AT 7.03e-05" (the result is the AT value).
    // The space after the colon tells these apart from "Options:plotwinsize=0".
    [GeneratedRegex(@"^(?<name>[A-Za-z_][\w.]*):\s+(?<expr>.+?)=(?<value>[-+]?[\d.]+(?:[eE][-+]?\d+)?)(?:\s+AT\s+(?<at>[-+]?[\d.]+(?:[eE][-+]?\d+)?))?(?:\s.*)?$")]
    private static partial Regex Single();

    [GeneratedRegex(@"^Total elapsed time:\s*(?<seconds>[\d.]+)\s*seconds", RegexOptions.IgnoreCase)]
    private static partial Regex Elapsed();
}
