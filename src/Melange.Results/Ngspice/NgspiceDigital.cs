using System.Globalization;
using Melange.Results.Digital;

namespace Melange.Results.Ngspice;

/// <summary>A digital net, as Melange noted it in the netlist.</summary>
/// <param name="Net">The net in the names of results: <c>x1:clk</c>.</param>
/// <param name="Node">The node in ngspice: <c>x1.melange_d_clk</c>.</param>
/// <param name="HighLevel">The voltage of a high level.</param>
public sealed record NgspiceDigitalNet(string Net, string Node, double HighLevel);

/// <summary>
/// Puts the digital signals into the results. ngspice leaves them out of its raw file, so Melange has it write them to a VCD file when
/// the run ends. That of a run with steps is made of those of the steps, each after a comment with its number.
/// </summary>
public static class NgspiceDigital
{
    private const string StepComment = "step";

    /// <summary>What goes before the VCD file of a step counted from 0, where those of several are put together.</summary>
    public static string HeaderOf(int step) => string.Create(CultureInfo.InvariantCulture, $"$comment {StepComment} {step + 1} $end\n");

    /// <summary>The plot with its digital signals.</summary>
    /// <param name="plot">An operating point, a DC sweep or a transient.</param>
    /// <param name="path">The VCD file.</param>
    /// <param name="nets">The nets that can be in it.</param>
    /// <param name="savedFrom">The time from which a transient was saved, as for <see cref="NgspiceRawReader.Open"/>.</param>
    /// <exception cref="RawFormatException">The file cannot be read.</exception>
    public static Plot Add(Plot plot, string path, IEnumerable<NgspiceDigitalNet> nets, double savedFrom = 0)
    {
        ArgumentNullException.ThrowIfNull(plot);
        ArgumentNullException.ThrowIfNull(nets);

        // A run has several sections when it has more signals than ngspice writes at once.
        var changes = new Dictionary<(int Run, string Node), IReadOnlyList<(double Time, LogicState State)>>();
        var step = 0;
        foreach (var section in VcdReader.Read(path))
        {
            step = section.Comments.Select(StepOf).FirstOrDefault(s => s is not null) ?? step;
            foreach (var (node, list) in section.Signals)
            {
                changes.TryAdd((step, node.ToLowerInvariant()), list);
            }
        }

        var found = nets.Where(n => changes.Keys.Any(k => k.Node == n.Node.ToLowerInvariant())).ToList();
        var axes = plot.Kind == AnalysisKind.Dc ? plot.Steps.Select(s => plot.Scale!.ToArray(s.Start, s.Count)).ToList() : null;
        return new Plot(plot.Name, plot.Kind, plot.Scale, plot.Vectors, plot.Steps, plot.IsComplex, plot.IsLogScale)
        {
            Digital = [.. found.Select(n => new DigitalSignal(n.Net, n.HighLevel, [.. plot.Steps.Select(s => WaveOf(n, s))]))],
        };

        LogicWave WaveOf(NgspiceDigitalNet net, StepRange run) =>
            run.Count == 0 || !changes.TryGetValue((run.Index, net.Node.ToLowerInvariant()), out var list) ? LogicWave.Empty
            : axes is not null ? OverSweep(list, axes[run.Index])
            : OverTime(list, savedFrom);
    }

    private static int? StepOf(string comment) =>
        comment.Split(' ') is [StepComment, var number] && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var step) && step > 0 ? step - 1 : null;

    private static LogicWave OverTime(IReadOnlyList<(double Time, LogicState State)> changes, double savedFrom)
    {
        var wave = new LogicWave.Builder();
        foreach (var (time, state) in changes)
        {
            wave.Add(Math.Max(time - savedFrom, 0), state);
        }

        return wave.Build();
    }

    /// <summary>A sweep can go down, and a state is that of the point where it changed: it begins at a point of the sweep.</summary>
    private static LogicWave OverSweep(IReadOnlyList<(double Time, LogicState State)> changes, double[] axis)
    {
        var states = new LogicState[axis.Length];
        var next = 0;
        var state = LogicState.Unknown;
        var tolerance = axis.Length > 1 ? Math.Abs(axis[1] - axis[0]) / 2 : 0;
        var isFalling = axis[^1] < axis[0];
        for (var i = 0; i < axis.Length; i++)
        {
            // The first one is the state at the start, whatever its time.
            while (next < changes.Count && (next == 0 || (isFalling ? changes[next].Time >= axis[i] - tolerance : changes[next].Time <= axis[i] + tolerance)))
            {
                state = changes[next++].State;
            }

            states[i] = state;
        }

        var wave = new LogicWave.Builder();
        foreach (var i in isFalling ? Enumerable.Range(0, axis.Length).Reverse() : Enumerable.Range(0, axis.Length))
        {
            wave.Add(axis[i], states[i]);
        }

        return wave.Build();
    }
}
