using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Results.LTspice;

/// <summary>A <c>.meas</c> result.</summary>
/// <param name="Name">The measurement's name, as LTspice prints it.</param>
/// <param name="Step">The step (from 1) of a stepped run; null when not stepped.</param>
/// <param name="Value">Null when the measurement failed. The value printed: for <c>t50: V(out)=0.5 AT 7e-5</c>, 0.5. For a complex (AC) value, its magnitude in dB.</param>
/// <param name="At">Where it was taken (<c>AT</c>): the crossing a <c>WHEN</c> found, or the point a <c>FIND ... AT</c> named; null when none is printed.</param>
/// <param name="Phase">For a complex (AC) value, its phase in degrees; null for a real value.</param>
/// <param name="Text">The log line it was read from.</param>
public sealed record Measurement(string Name, int? Step, double? Value, string Text, double? At = null, double? Phase = null)
{
    public bool Failed => Value is null;

    /// <summary>Whether the value is complex: <see cref="Value"/> is a magnitude in dB and <see cref="Phase"/> is set.</summary>
    public bool IsComplex => Phase is not null;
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
                var (value, phase) = Value(match.Groups["value"].Value);
                var at = match.Groups["at"].Success ? Number(match.Groups["at"].Value) : null;
                measurements.Add(new Measurement(match.Groups["name"].Value, null, value, line, at, phase));
            }
            else if ((match = Interval().Match(line)).Success)
            {
                measurements.Add(new Measurement(match.Groups["name"].Value, null, Number(match.Groups["value"].Value), line));
            }
            else if ((match = Elapsed().Match(line)).Success && Number(match.Groups["seconds"].Value) is { } seconds)
            {
                elapsed = TimeSpan.FromSeconds(seconds);
            }
        }

        return new LTspiceLog(elapsed is null ? messages : [.. messages.Select(AfterFinishedRun)], steps, measurements, elapsed);
    }

    /// <summary>Whether one log line is an error, a warning, or neither (null), by the same rules as <see cref="Parse"/>.</summary>
    /// <param name="line">The line.</param>
    /// <param name="finished">Whether the run it belongs to finished (<see cref="LTspiceLog.Finished"/>).</param>
    public static bool? Classify(string line, bool finished = false)
    {
        ArgumentNullException.ThrowIfNull(line);
        var messages = Parse(line).Messages;
        return messages.Count == 0 ? null : (finished ? AfterFinishedRun(messages[0]) : messages[0]).IsError;
    }

    /// <summary>
    /// LTspice points at a line both for what is wrong with it and for what it adjusted (<c>Limiting rise time to 5e-05.</c>), in
    /// the same form. Only an error keeps it from running, so after a finished run the message was about an adjustment.
    /// </summary>
    private static LogMessage AfterFinishedRun(LogMessage message) =>
        message is { File: not null, IsError: true } && !AbortMarkers.Any(m => message.Text.Contains(m, StringComparison.OrdinalIgnoreCase))
            ? message with { IsError = false }
            : message;

    /// <summary>
    /// The dataset with what the log adds: each plot's steps labelled with the log's <c>.step</c> values (when the
    /// counts match), and the log's measurements.
    /// </summary>
    public static Dataset WithStepParameters(Dataset dataset, LTspiceLog log)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(log);
        var plots = dataset.Plots.Select(plot => plot.IsStepped && plot.Steps.Count == log.Steps.Count
            ? new Plot(plot.Name, plot.Kind, plot.Scale, plot.Vectors, [.. plot.Steps.Select((s, i) => s with { Parameters = log.Steps[i] })], plot.IsComplex, plot.IsLogScale)
            : plot).ToList();
        return new Dataset(dataset.Path, dataset.Title, plots, () => dataset.DataReads, dataset)
        {
            // LTspice numbers steps from 1.
            Measurements = [.. log.Measurements.Select(m => new MeasuredValue(m.Name, m.Step - 1, m.Value, m.At, m.Phase))],
        };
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
            // A stepped temperature has its unit: temp=25°.
            if (eq > 0 && Number(part[(eq + 1)..].TrimEnd('°')) is { } value)
            {
                values[part[..eq]] = value;
            }
        }

        return values;
    }

    /// <summary>
    /// "Measurement: name", a column header (<c>step V(out) at</c>, <c>step MAX(V(out)) FROM TO</c>), then
    /// "step value ..." rows until a blank line.
    /// </summary>
    private static int ParseTable(string[] lines, int start, string name, List<Measurement> measurements)
    {
        var header = start + 1 < lines.Length ? lines[start + 1].Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        var atColumn = Array.FindIndex(header, h => h.Equals("at", StringComparison.OrdinalIgnoreCase));
        var i = start + 2;
        for (; i < lines.Length && lines[i].Trim().Length > 0; i++)
        {
            var columns = lines[i].Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length >= 2 && int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var step))
            {
                var (value, phase) = Value(columns[1]);
                var at = atColumn > 1 && atColumn < columns.Length ? Number(columns[atColumn]) : null;
                measurements.Add(new Measurement(name, step, value, lines[i].Trim(), at, phase));
            }
        }

        return i;
    }

    /// <summary>
    /// A printed value: a number, or a complex one as LTspice prints AC values, <c>(-3.01dB,-45°)</c> (magnitude in
    /// dB and phase) or <c>(0.5,-0.5)</c> (real and imaginary parts). Complex values come back as dB and degrees.
    /// </summary>
    private static (double? Value, double? Phase) Value(string text)
    {
        text = text.Trim();
        if (!text.StartsWith('(') || !text.EndsWith(')'))
        {
            return (Number(text), null);
        }

        var parts = text[1..^1].Split(',');
        if (parts.Length != 2)
        {
            return (null, null);
        }

        var first = parts[0].Trim();
        // The degree sign may arrive in any encoding; the number before it is what counts.
        var second = new string([.. parts[1].Trim().TakeWhile(c => char.IsAsciiDigit(c) || c is '-' or '+' or '.' or 'e' or 'E')]);
        if (first.EndsWith("dB", StringComparison.OrdinalIgnoreCase))
        {
            return Number(first[..^2]) is { } db && Number(second) is { } degrees ? (db, degrees) : (null, null);
        }

        if (Number(first) is not { } re || Number(second) is not { } im)
        {
            return (null, null);
        }

        var magnitude = Math.Sqrt((re * re) + (im * im));
        return (20 * Math.Log10(magnitude), Math.Atan2(im, re) * 180 / Math.PI);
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
    [GeneratedRegex(@"^(?<name>[A-Za-z_][\w.]*):\s+(?<expr>.+?)=(?<value>[-+]?[\d.]+(?:[eE][-+]?\d+)?|\([^)]*\))(?:\s+AT\s+(?<at>[-+]?[\d.]+(?:[eE][-+]?\d+)?))?(?:\s.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Single();

    // "rise=0.000587 FROM 0.000156 TO 0.000743", the time between two crossings (TRIG ... TARG), printed without an expression.
    [GeneratedRegex(@"^(?<name>[A-Za-z_][\w.]*)=(?<value>[-+]?[\d.]+(?:[eE][-+]?\d+)?)\s+FROM\s+\S+\s+TO\s+\S+$", RegexOptions.IgnoreCase)]
    private static partial Regex Interval();

    [GeneratedRegex(@"^Total elapsed time:\s*(?<seconds>[\d.]+)\s*seconds", RegexOptions.IgnoreCase)]
    private static partial Regex Elapsed();
}
