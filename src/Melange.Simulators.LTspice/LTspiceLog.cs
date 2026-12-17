using System.Text.RegularExpressions;
using Melange.Core.Diagnostics;
using Melange.Netlist;
using Melange.Results.LTspice;
using Melange.Simulation;

namespace Melange.Simulators.LTspice;

/// <summary>Reads LTspice's <c>.log</c> files, which are UTF-8 in recent versions and UTF-16 in older ones.</summary>
public static partial class LTspiceLog
{
    public const string SimulatorErrorCode = "ltspice.error";

    public static string ReadText(string path) => Decode(File.ReadAllBytes(path));

    /// <summary>Decodes log bytes; see <see cref="LTspiceLogReader.Decode"/>.</summary>
    public static string Decode(byte[] bytes) => LTspiceLogReader.Decode(bytes);

    public static LogLevel LevelOf(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var trimmed = line.TrimStart();
        return LocatedMessage().IsMatch(trimmed) ||
               trimmed.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("Fatal", StringComparison.OrdinalIgnoreCase)
            ? LogLevel.Error
            : trimmed.StartsWith("Warning", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warning : LogLevel.Info;
    }

    /// <summary>
    /// Turns <c>&lt;netlist&gt;(3): message</c> lines into diagnostics on the objects that produced
    /// those netlist lines, through the source map.
    /// </summary>
    public static IEnumerable<Diagnostic> Diagnostics(string logText, string netlistFileName, SourceMap sourceMap)
    {
        ArgumentNullException.ThrowIfNull(logText);
        ArgumentNullException.ThrowIfNull(sourceMap);

        foreach (var line in logText.ReplaceLineEndings("\n").Split('\n'))
        {
            var match = LocatedMessage().Match(line);
            if (!match.Success || !Path.GetFileName(match.Groups["file"].Value.Trim()).Equals(netlistFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lineNumber = int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture);
            var diagnostic = Diagnostic.Error(SimulatorErrorCode, $"LTspice: {match.Groups["message"].Value.Trim()}")
                .At(new SourceLocation(netlistFileName, lineNumber, 1));
            yield return sourceMap.OriginOfLine(lineNumber) is { } origin ? diagnostic.For(origin.Object) : diagnostic;
        }
    }

    // "<file>.net(12): message", matching the last "(digits):" so paths with parentheses work.
    [GeneratedRegex(@"^(?<file>.+\.\w+)\((?<line>\d+)\):\s*(?<message>.+)$")]
    private static partial Regex LocatedMessage();
}
