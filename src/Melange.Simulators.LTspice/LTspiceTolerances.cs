using System.Globalization;
using System.Text;
using Melange.Netlist;

namespace Melange.Simulators.LTspice;

/// <summary>Writes tolerance runs in LTspice's syntax: the run number is stepped, and a table per part gives its deviation in each run.</summary>
internal static class LTspiceTolerances
{
    private const int LineWidth = 100;

    /// <summary>The <c>.step</c> line and the tables; none without tolerance runs.</summary>
    public static IEnumerable<string> Lines(ToleranceRuns? runs, ToleranceParameters parameters)
    {
        if (runs is null)
        {
            yield break;
        }

        yield return $".step param {ToleranceRuns.RunParameter} 0 {Text(runs.Count - 1)} 1";
        foreach (var (name, deviations) in parameters.Values)
        {
            var line = new StringBuilder($".param {name}={{table({ToleranceRuns.RunParameter}");
            var start = 0;
            for (var run = 0; run < deviations.Length; run++)
            {
                if (line.Length - start > LineWidth)
                {
                    line.Append('\n');
                    start = line.Length;
                    line.Append("+ ");
                }

                line.Append(',').Append(Text(run)).Append(',').Append(deviations[run].ToString("0.#######", CultureInfo.InvariantCulture));
            }

            yield return line.Append(")}").ToString();
        }
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}
