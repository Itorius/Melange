using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Melange.Results;

/// <summary>
/// The names of S-parameter results. ngspice calls them <c>S_2_1</c>, or <c>v(S_2_1)</c> before version 43; here they are <c>S21</c>, and
/// <c>S10_1</c> where the two numbers would run together. The noise figure and what goes with it are a plot of their own, as they are
/// real numbers: <c>NF</c> and <c>NFmin</c> in dB, and the noise resistance <c>Rn</c>.
/// </summary>
public static partial class SParameterVectors
{
    public const string NoisePlotName = "Noise figure";
    public const string NoiseFigure = "NF";
    public const string MinimumNoiseFigure = "NFmin";
    public const string NoiseResistance = "Rn";

    /// <summary>The reflection of the source that gives the lowest noise figure.</summary>
    public const string OptimumSource = "Sopt";

    /// <summary>The name of one parameter, such as <c>S21</c> for the wave out of port 2 due to port 1.</summary>
    public static string Name(char kind, int to, int from) =>
        string.Create(CultureInfo.InvariantCulture, $"{kind}{to}{(to > 9 || from > 9 ? "_" : "")}{from}");

    /// <summary>The port whose reflection a vector is: 1 for <c>S11</c>, and for the source that gives the lowest noise; null for the others.</summary>
    public static int? ReflectionPort(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Equals(OptimumSource, StringComparison.OrdinalIgnoreCase) ? 1
            : Reflection().Match(name) is { Success: true } match ? int.Parse(match.Groups["port"].ValueSpan, CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>How many ports the results are of; 0 when they have no S-parameters.</summary>
    public static int PortCount(Plot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        var count = 0;
        while (plot.Kind == AnalysisKind.SParameters && plot.Find(Name('S', count + 1, count + 1)) is not null)
        {
            count++;
        }

        return count;
    }

    /// <summary>The vector of a variable; null for node voltages and currents, which are those of the last port ngspice drove.</summary>
    internal static ResultVector? Of(string variable, IVectorStorage storage)
    {
        if (Parameter().Match(variable) is { Success: true } match)
        {
            var kind = match.Groups["kind"].Value[0];
            return new ResultVector(
                Name(kind, int.Parse(match.Groups["to"].ValueSpan, CultureInfo.InvariantCulture), int.Parse(match.Groups["from"].ValueSpan, CultureInfo.InvariantCulture)),
                VectorKind.Other, storage, kind switch { 'Y' => "S", 'Z' => "Ω", _ => "" });
        }

        return Inner(variable) == "SOpt" ? new ResultVector(OptimumSource, VectorKind.Other, storage, "") : null;
    }

    /// <summary>The plot with the noise figure; null when it was not asked for.</summary>
    internal static Plot? NoiseOf(IReadOnlyList<string> variables, IReadOnlyList<IVectorStorage> storages, Plot plot)
    {
        var vectors = variables.Select((v, i) => Inner(v) switch
        {
            "NF" => new ResultVector(NoiseFigure, VectorKind.Other, new RealPartStorage(storages[i]), "dB"),
            "NFmin" => new ResultVector(MinimumNoiseFigure, VectorKind.Other, new RealPartStorage(storages[i]), "dB"),
            "Rn" => new ResultVector(NoiseResistance, VectorKind.Other, new RealPartStorage(storages[i]), "Ω"),
            _ => null,
        }).OfType<ResultVector>().ToList();
        return vectors.Count == 0 ? null : new Plot(NoisePlotName, AnalysisKind.SParameters, plot.Scale, vectors, plot.Steps, isComplex: false, plot.IsLogScale);
    }

    /// <summary>Names of nets are in lower case, so <c>v(nf)</c> is one.</summary>
    private static string Inner(string name) => name.StartsWith("v(", StringComparison.Ordinal) && name.EndsWith(')') ? name[2..^1] : name;

    [GeneratedRegex(@"\A(?:v\()?(?<kind>[SYZ])_(?<to>\d{1,4})_(?<from>\d{1,4})\)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    [GeneratedRegex(@"\AS(?:(?<port>[1-9])\k<port>|(?<port>\d{2,4})_\k<port>)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Reflection();

    private sealed class RealPartStorage(IVectorStorage values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => false;

        public double GetReal(int index) => values.GetReal(index);

        public Complex GetComplex(int index) => GetReal(index);

        public void ReadReal(int start, Span<double> destination) => values.ReadReal(start, destination);
    }
}
