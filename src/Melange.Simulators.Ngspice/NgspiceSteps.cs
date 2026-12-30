using System.Globalization;
using System.Text;
using Melange.Analysis;
using Melange.Netlist;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// The steps of a netlist. ngspice has no <c>.step</c>, so Melange runs the circuit once per value. The netlist it writes is the
/// one of the first step, with comments that say what the lines after them become in the others:
/// <code>
/// * stepped by Melange: R 1000 2200 4700
/// .param R=1000
/// </code>
/// Several of them are nested, the last one changing fastest. A line after <c>* varied by Melange:</c> has a value of its own in each
/// step of the one before, which is how the parts of tolerance runs get theirs. So the file by itself says what was run.
/// </summary>
internal sealed class NgspiceSteps
{
    /// <summary>More runs than this is almost certainly a mistake.</summary>
    public const long MaxCount = ParameterSweep.MaxRuns;

    private const string SteppedComment = "* stepped by Melange: ";
    private const string VariedComment = "* varied by Melange: ";
    private const string MoreComment = "* and: ";
    private const int ValuesPerLine = 12;

    private readonly string[] _lines;
    private readonly List<Axis> _axes;

    private NgspiceSteps(string[] lines, List<Axis> axes)
    {
        _lines = lines;
        _axes = axes;
        Count = axes.Aggregate(1, (count, axis) => checked(count * axis.Values.Count));
    }

    public int Count { get; }

    /// <summary>What a line starts with, and its number; it ends with the value.</summary>
    private sealed record Setting(int Line, string Start, List<double> Values);

    private sealed record Axis(string Name, List<double> Values, List<Setting> Settings);

    /// <summary>The lines that step something.</summary>
    /// <param name="name">What it is called in the results.</param>
    /// <param name="start">The statement that sets it, up to the value.</param>
    /// <param name="values">Its values.</param>
    public static IEnumerable<string> Stepped(string name, string start, IReadOnlyList<double> values) => Lines(SteppedComment + name, start, values);

    /// <summary>The lines of something that changes with what was stepped last.</summary>
    /// <param name="start">The statement that sets it, up to the value.</param>
    /// <param name="values">Its value in each step.</param>
    public static IEnumerable<string> Varied(string start, IReadOnlyList<double> values) => Lines(VariedComment.TrimEnd(), start, values);

    private static IEnumerable<string> Lines(string comment, string start, IReadOnlyList<double> values)
    {
        foreach (var (i, chunk) in values.Chunk(ValuesPerLine).Index())
        {
            yield return (i == 0 ? comment + " " : MoreComment) + string.Join(' ', chunk.Select(Text));
        }

        yield return start + Text(values[0]);
    }

    /// <summary>The steps a netlist describes; null when it is to be run once, as it is.</summary>
    public static NgspiceSteps? Parse(string netlist)
    {
        ArgumentNullException.ThrowIfNull(netlist);
        if (!netlist.Contains(SteppedComment, StringComparison.Ordinal))
        {
            return null;
        }

        var lines = netlist.ReplaceLineEndings("\n").Split('\n');
        var axes = new List<Axis>();
        List<double>? open = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith(SteppedComment, StringComparison.Ordinal))
            {
                var words = line[SteppedComment.Length..].Split(' ', 2);
                axes.Add(new Axis(words[0], open = [.. Numbers(words.ElementAtOrDefault(1) ?? "")], []));
            }
            else if (axes.Count > 0 && line.StartsWith(VariedComment, StringComparison.Ordinal))
            {
                open = [.. Numbers(line[VariedComment.Length..])];
            }
            else if (open is not null && line.StartsWith(MoreComment, StringComparison.Ordinal))
            {
                open.AddRange(Numbers(line[MoreComment.Length..]));
            }
            else if (open is not null)
            {
                axes[^1].Settings.Add(new Setting(i, line[..(line.LastIndexOfAny(['=', ' ']) + 1)], open));
                open = null;
            }
        }

        // Someone changed the file.
        return axes.Exists(a => a.Values.Count == 0 || a.Settings.Exists(s => s.Values.Count != a.Values.Count)) || axes.Aggregate(1.0, (n, a) => n * a.Values.Count) > MaxCount
            ? throw new FormatException("The comments that describe the steps of the netlist are damaged.")
            : new NgspiceSteps(lines, axes);
    }

    /// <summary>The values that are stepped, by name, in a step counted from 0.</summary>
    public IReadOnlyDictionary<string, double> ParametersOf(int step)
    {
        var parameters = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (axis, index) in IndicesOf(step))
        {
            parameters[axis.Name] = axis.Values[index];
        }

        return parameters;
    }

    /// <summary>The netlist of a step counted from 0. It has the same lines, so messages about them still fit.</summary>
    public string NetlistOf(int step)
    {
        var lines = (string[])_lines.Clone();
        foreach (var (axis, index) in IndicesOf(step))
        {
            foreach (var setting in axis.Settings)
            {
                lines[setting.Line] = setting.Start + Text(setting.Values[index]);
            }
        }

        // ngspice copies the title to its results, so they say which step they are of.
        lines[0] = string.Create(CultureInfo.InvariantCulture, $"{lines[0]} (step {step + 1} of {Count})");
        return string.Join('\n', lines);
    }

    /// <summary>What to call a step counted from 0: <c>step 3 (R=4700)</c>.</summary>
    public string NameOf(int step) => string.Create(CultureInfo.InvariantCulture, $"step {step + 1} ({ValuesOf(step)})");

    /// <summary>The values of a step, for a message.</summary>
    public string ValuesOf(int step)
    {
        var text = new StringBuilder();
        foreach (var (name, value) in ParametersOf(step))
        {
            text.Append(text.Length > 0 ? ", " : "").Append(name.Equals(ToleranceRuns.RunParameter, StringComparison.OrdinalIgnoreCase) ? "run" : name).Append('=').Append(value.ToString("G6", CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    private List<(Axis Axis, int Index)> IndicesOf(int step)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(step);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(step, Count);
        var indices = new List<(Axis, int)>();
        foreach (var axis in Enumerable.Reverse(_axes))
        {
            indices.Insert(0, (axis, step % axis.Values.Count));
            step /= axis.Values.Count;
        }

        return indices;
    }

    private static IEnumerable<double> Numbers(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => double.Parse(w, CultureInfo.InvariantCulture));

    private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
