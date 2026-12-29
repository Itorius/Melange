using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Melange.Core.Units;
using Melange.Results;
using Melange.Simulation;

namespace Melange.Testing;

/// <summary>
/// Works out the frequency response of <see cref="RcProject"/> from its netlist, with <c>.param</c> numbers and tables, one step
/// for each set the optimizer tries. For <see cref="FakeBackend.Results"/>.
/// </summary>
internal static partial class RcSolver
{
    private const int Points = 401;

    public static Plot Solve(ResultFiles files)
    {
        var netlist = File.ReadAllText(files.Netlist).ReplaceLineEndings("\n").Replace("\n+", "", StringComparison.Ordinal);
        var step = Step().Match(netlist);
        var sets = step.Success ? int.Parse(step.Groups["last"].Value, CultureInfo.InvariantCulture) + 1 : 1;
        double[] frequencies = [.. Enumerable.Range(0, Points).Select(i => Math.Pow(10, i / 50.0))];
        var values = new List<Complex>();
        for (var set = 0; set < sets; set++)
        {
            var rc = Value(netlist, "R1", set) * Value(netlist, "C1", set);
            values.AddRange(frequencies.Select(f => 1 / new Complex(1, 2 * Math.PI * f * rc)));
        }

        return new Plot(
            "AC Analysis",
            AnalysisKind.Ac,
            new ResultVector("frequency", VectorKind.Frequency, new Storage([.. Enumerable.Repeat(frequencies, sets).SelectMany(f => f).Select(f => new Complex(f, 0))])),
            [new ResultVector("V(out)", VectorKind.Voltage, new Storage([.. values]))],
            [.. Enumerable.Range(0, sets).Select(s => new StepRange(s, s * Points, Points, new Dictionary<string, double>()))],
            isComplex: true,
            isLogScale: true);
    }

    private static double Value(string netlist, string part, int set)
    {
        var text = Regex.Match(netlist, $@"^{part} \S+ \S+ (?<value>\S+)", RegexOptions.Multiline).Groups["value"].Value;
        while (text.StartsWith('{'))
        {
            text = Regex.Match(netlist, $@"[ ]{Regex.Escape(text[1..^1])}=(?<value>\{{[^}}]*\}}|\S+)", RegexOptions.IgnoreCase).Groups["value"].Value;
            if (Table().Match(text) is { Success: true } table)
            {
                text = table.Groups["list"].Value.Split(',')[(2 * set) + 1];
            }
        }

        return EngineeringNotation.TryParseNumber(text, ScaleRules.Spice, out var number, out _) ? number : throw new FormatException($"{part}: {text}");
    }

    [GeneratedRegex(@"^\.step param \S+ 0 (?<last>\d+) 1", RegexOptions.Multiline)]
    private static partial Regex Step();

    [GeneratedRegex(@"^\{table\(\w+,(?<list>.*)\)\}$")]
    private static partial Regex Table();

    private sealed class Storage(Complex[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => true;

        public double GetReal(int index) => values[index].Real;

        public Complex GetComplex(int index) => values[index];
    }
}
