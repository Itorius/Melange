using System.Globalization;
using System.Text;
using Melange.Results.Digital;

namespace Melange.Results;

/// <summary>A curve in a CSV file: a vector, under the name the user knows it by.</summary>
/// <param name="Name">The name, such as <c>V(out)</c>.</param>
/// <param name="Vector">Its values; complex ones (AC) become a magnitude in dB and a phase.</param>
/// <param name="Phase">The phase in degrees of a complex vector; null gives each point's own, between -180 and 180.</param>
/// <param name="Cartesian">Whether complex values become a real and an imaginary part instead.</param>
public sealed record CsvCurve(string Name, ResultVector Vector, ResultVector? Phase = null, bool Cartesian = false);

/// <summary>
/// Writes results as CSV (docs/architecture/06-results.md): a header with units, a row per sample, a point for the decimal
/// and a comma between values in every locale. Runs of a sweep go below each other, told apart by columns with the swept
/// values, which is the form spreadsheets and data tools filter and pivot. A digital signal changes between samples, so each
/// change has a row too, where the other curves are on the straight line between theirs; its states are 0, 1, x and z.
/// </summary>
public static class CsvExport
{
    /// <summary>Writes curves over the plot's scale. Streams, so a result larger than memory can be written.</summary>
    /// <param name="output">Where to write; it stays open.</param>
    /// <param name="scale">The x axis.</param>
    /// <param name="curves">The curves, in column order.</param>
    /// <param name="runs">The runs to write, with a column for each of their parameters.</param>
    /// <param name="runNames">New names for parameters, for ones the user does not know.</param>
    /// <param name="cancellationToken">Stops between rows.</param>
    public static void WriteCurves(Stream output, ResultVector scale, IReadOnlyList<CsvCurve> curves, IReadOnlyList<StepRange> runs, IReadOnlyDictionary<string, string>? runNames = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(scale);
        ArgumentNullException.ThrowIfNull(curves);
        ArgumentNullException.ThrowIfNull(runs);
        var parameters = runs.SelectMany(r => r.Parameters.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var header = new List<string>(parameters.Select(p => runNames?.GetValueOrDefault(p) ?? p));

        // Runs whose values the simulator did not tell have only their number.
        var numbered = parameters.Count == 0 && runs.Count > 1;
        if (numbered)
        {
            header.Add("step");
        }

        header.Add(Named(scale.Name, scale.Unit));
        foreach (var curve in curves)
        {
            if (curve.Vector.IsComplex && curve.Cartesian)
            {
                header.Add(Named(curve.Name + " real", curve.Vector.Unit));
                header.Add(Named(curve.Name + " imaginary", curve.Vector.Unit));
            }
            else if (curve.Vector.IsComplex)
            {
                header.Add(Named(curve.Name, "dB"));
                header.Add(Named(curve.Name + " phase", "deg"));
            }
            else
            {
                header.Add(Named(curve.Name, curve.Vector.Unit));
            }
        }

        using var writer = Writer(output, header);
        WriteRow(writer, header);
        var row = new StringBuilder();
        foreach (var run in runs)
        {
            var start = string.Concat(parameters.Select(p => (run.Parameters.FirstOrDefault(v => v.Key.Equals(p, StringComparison.OrdinalIgnoreCase)) is { Key: not null } value ? Number(value.Value) : "") + ","))
                + (numbered ? (run.Index + 1).ToString(CultureInfo.InvariantCulture) + "," : "");
            var lanes = curves.Select(c => LogicLane.Of(c.Vector)?.Read(scale, run)).ToList();
            var changes = ChangesIn(curves, lanes, run.Index);
            var next = 0;
            for (var i = run.Start; i < run.Start + run.Count; i++)
            {
                if ((i & 0xFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                for (; next < changes.Count && changes[next] <= scale[i]; next++)
                {
                    if (i > run.Start && changes[next] > scale[i - 1] && changes[next] < scale[i])
                    {
                        WriteBetween(start, i, changes[next]);
                    }
                }

                row.Clear().Append(start).Append(Number(scale[i]));
                foreach (var (curve, lane) in curves.Zip(lanes))
                {
                    row.Append(',');
                    if (lane is not null)
                    {
                        row.Append(TextOf(lane, scale[i]));
                    }
                    else if (curve.Vector.IsComplex)
                    {
                        var value = curve.Vector.GetComplex(i);
                        if (curve.Cartesian)
                        {
                            row.Append(Number(value.Real)).Append(',').Append(Number(value.Imaginary));
                            continue;
                        }

                        row.Append(Number(20 * Math.Log10(value.Magnitude))).Append(',').Append(Number(curve.Phase is { } phase ? phase[i] : value.Phase * 180 / Math.PI));
                    }
                    else
                    {
                        row.Append(curve.Vector.Storage is DigitalStorage digital ? VoltageOf(digital, digital.StateAt(i)) : Number(curve.Vector[i]));
                    }
                }

                writer.Write(row.Append("\r\n"));
            }

            void WriteBetween(string before, int after, double x)
            {
                var part = (x - scale[after - 1]) / (scale[after] - scale[after - 1]);
                row.Clear().Append(before).Append(Number(x));
                foreach (var (vector, lane) in curves.Select(c => c.Vector).Zip(lanes))
                {
                    row.Append(',').Append(lane is not null ? TextOf(lane, x)
                        : vector.Storage is DigitalStorage digital ? VoltageOf(digital, digital.Signal.Runs[run.Index].At(x))
                        : Number(vector[after - 1] + (part * (vector[after] - vector[after - 1]))));
                }

                writer.Write(row.Append("\r\n"));
            }
        }
    }

    /// <summary>When the digital signals among the curves change in a run. Only transients have them, and those are real.</summary>
    private static List<double> ChangesIn(IReadOnlyList<CsvCurve> curves, IReadOnlyList<BusWave?> lanes, int run)
    {
        if (curves.Any(c => c.Vector.IsComplex))
        {
            return [];
        }

        // The first one is the start.
        var times = new List<double>();
        foreach (var lane in lanes.OfType<BusWave>().Where(l => l.Count > 1))
        {
            times.AddRange(lane.Times[1..]);
        }

        foreach (var signal in curves.Select(c => c.Vector.Storage).OfType<DigitalStorage>().Select(d => d.Signal).Distinct())
        {
            times.AddRange(signal.Runs[run].Times is { Length: > 1 } all ? all[1..] : []);
        }

        return [.. times.Distinct().Order()];
    }

    private static string TextOf(BusWave lane, double x) => lane.IndexAt(x) is >= 0 and var at ? lane.TextAt(at) : "";

    private static string VoltageOf(DigitalStorage digital, LogicState? state) => state is { } known ? Number(known.ToNumber() * digital.High) : "";

    /// <summary>Writes single values, such as an operating point: a row for each with its name, value and unit.</summary>
    public static void WriteValues(Stream output, IEnumerable<CsvCurve> values)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(values);
        var rows = values.Where(v => v.Vector.Length > 0)
            .Select(v => new[] { v.Name, v.Vector.Storage is DigitalStorage digital ? (digital.Logic is null ? VoltageOf(digital, digital.StateAt(0)) : digital.StateAt(0)?.ToText() ?? "") : Number(v.Vector.IsComplex ? v.Vector.GetComplex(0).Magnitude : v.Vector[0]), Ascii(v.Vector.Unit) })
            .Prepend(["name", "value", "unit"])
            .ToList();
        using var writer = Writer(output, rows.Select(r => r[0]));
        foreach (var row in rows)
        {
            WriteRow(writer, row);
        }
    }

    // Excel takes a file without a byte order mark for the system's code page. Plain ASCII needs none, and other tools trip over it.
    private static StreamWriter Writer(Stream output, IEnumerable<string> names) =>
        new(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: !names.All(n => System.Text.Ascii.IsValid(n))), 1 << 16, leaveOpen: true);

    private static void WriteRow(StreamWriter writer, IEnumerable<string> cells) => writer.Write(string.Join(',', cells.Select(Quoted)) + "\r\n");

    private static string Quoted(string cell) =>
        cell.AsSpan().IndexOfAny("\",\r\n") >= 0 ? $"\"{cell.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : cell;

    private static string Named(string name, string unit) => unit.Length == 0 ? name : $"{name} ({Ascii(unit)})";

    private static string Ascii(string unit) => unit
        .Replace("√Hz", "sqrt(Hz)", StringComparison.Ordinal)
        .Replace("Ω", "Ohm", StringComparison.Ordinal)
        .Replace("°", "deg", StringComparison.Ordinal);

    /// <summary>
    /// The shortest text that reads back as the same number; a gap is an empty cell. Simulators store most values in single
    /// precision, where 0.1 is 0.1 and not 0.10000000149.
    /// </summary>
    private static string Number(double value) =>
        double.IsNaN(value) ? ""
            : (float)value == value ? ((float)value).ToString("R", CultureInfo.InvariantCulture)
            : value.ToString("R", CultureInfo.InvariantCulture);
}
