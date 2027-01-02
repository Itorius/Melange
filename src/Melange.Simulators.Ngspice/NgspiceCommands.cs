using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Melange.Netlist;
using Melange.Results.Ngspice;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// The commands with which Melange runs a circuit that has digital nets. ngspice does not put their signals into its raw file, but it can
/// write them to a VCD file when the run is over. Commands are refused in everything that comes from a project or a model
/// (<see cref="NgspiceSafety"/>), so these are in a file of their own, which loads the netlist after it was checked. The netlist has a comment for each net:
/// <code>
/// * digital net by Melange: x1:clk 5
/// </code>
/// That is the net in the names of results, and the voltage of its high level.
/// </summary>
internal static partial class NgspiceCommands
{
    /// <summary>What ngspice writes to its log last. With a command file it ends with code 0 also when the circuit failed.</summary>
    private const string Finished = "Finished for Melange";

    private const string NetComment = "* digital net by Melange: ";

    /// <summary>How many signals <c>eprvcd</c> takes at once.</summary>
    internal const int MaxSignals = 93;

    /// <param name="path">The net's path in the netlist: <c>X1:clk</c>.</param>
    /// <param name="highLevel">The voltage of its high level.</param>
    public static string CommentFor(string path, double highLevel) => string.Create(CultureInfo.InvariantCulture, $"{NetComment}{path.ToLowerInvariant()} {highLevel:R}");

    /// <summary>The digital nets a netlist has comments for. Names that could be more than names are left out, as anyone can write a comment.</summary>
    public static IReadOnlyList<NgspiceDigitalNet> NetsOf(IEnumerable<string> netlist) =>
        [.. netlist.Where(l => l.StartsWith(NetComment, StringComparison.Ordinal))
            .Select(l => l[NetComment.Length..].Split(' '))
            .Where(w => w.Length == 2 && NetPath().IsMatch(w[0]) && double.TryParse(w[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            .Select(w => new NgspiceDigitalNet(w[0], NgspiceSignals.NodePath(LogicNets.NodeOf(w[0])), double.Parse(w[1], CultureInfo.InvariantCulture)))
            .DistinctBy(n => n.Node)];

    /// <summary>The command file.</summary>
    /// <param name="netlist">The name of the netlist, in the folder ngspice runs in.</param>
    /// <param name="raw">The name of the file for the vectors.</param>
    /// <param name="vcd">The name of the file for the digital signals.</param>
    /// <param name="nets">The digital nets.</param>
    public static string Text(string netlist, string raw, string vcd, IReadOnlyList<NgspiceDigitalNet> nets)
    {
        var text = new StringBuilder($"* Written by Melange for this run.\n.control\nset noaskquit\nsource {netlist}\nrun {raw}\n");
        foreach (var (i, chunk) in nets.Chunk(MaxSignals).Index())
        {
            text.Append("eprvcd ").AppendJoin(' ', chunk.Select(n => n.Node)).Append(i == 0 ? " > " : " >> ").Append(vcd).Append('\n');
        }

        return text.Append($"echo {Finished}\nquit\n.endc\n.end\n").ToString();
    }

    /// <summary>Whether ngspice went through the whole command file.</summary>
    public static bool HasFinished(IEnumerable<string> log) => log.Any(l => l.Trim() == Finished);

    [GeneratedRegex(@"\A[a-z0-9_]+(:[a-z0-9_]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NetPath();
}
