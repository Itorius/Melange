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

    /// <summary>
    /// The level of one log line, by the rules of <see cref="LTspiceLogReader"/> (abort messages are errors; what a
    /// <paramref name="finished"/> run says about a netlist line is a warning).
    /// </summary>
    public static LogLevel LevelOf(string line, bool finished = false)
    {
        ArgumentNullException.ThrowIfNull(line);
        return LTspiceLogReader.Classify(line, finished) switch
        {
            true => LogLevel.Error,
            false => LogLevel.Warning,
            null => LogLevel.Info,
        };
    }

    /// <summary>
    /// Turns <c>&lt;netlist&gt;(3): message</c> lines into diagnostics on the objects that produced
    /// those netlist lines, through the source map.
    /// </summary>
    public static IEnumerable<Diagnostic> Diagnostics(string logText, string netlistFileName, SourceMap sourceMap)
    {
        ArgumentNullException.ThrowIfNull(logText);
        ArgumentNullException.ThrowIfNull(sourceMap);

        var finished = LTspiceLogReader.Parse(logText).Finished;
        foreach (var line in logText.ReplaceLineEndings("\n").Split('\n'))
        {
            var trimmed = line.Trim();
            var match = LocatedMessage().Match(trimmed);
            var file = match.Groups["file"].Value.Trim();

            // Split on both separators: LTspice under Wine or on macOS may still write Windows paths.
            var fileName = file[(file.LastIndexOfAny(['\\', '/']) + 1)..];
            if (!match.Success || !fileName.Equals(netlistFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lineNumber = int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture);
            var message = match.Groups["message"].Value.Trim();
            var text = $"LTspice: {message}";
            var diagnostic = (LevelOf(trimmed, finished) != LogLevel.Error
                    ? Diagnostic.Warning(SimulatorErrorCode, text)
                    : Diagnostic.Error(SimulatorErrorCode, text))
                .At(new SourceLocation(netlistFileName, lineNumber, 1));
            yield return sourceMap.OriginOfLine(lineNumber) is { } origin ? diagnostic.For(origin.Object) : diagnostic;
        }
    }

    // "<file>.net(12): message", matching the last "(digits):" so paths with parentheses work.
    [GeneratedRegex(@"^(?<file>.+\.\w+)\((?<line>\d+)\):\s*(?<message>.+)$")]
    private static partial Regex LocatedMessage();
}
