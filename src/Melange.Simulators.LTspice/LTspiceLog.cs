using System.Text;
using System.Text.RegularExpressions;
using Melange.Core.Diagnostics;
using Melange.Netlist;
using Melange.Simulation;

namespace Melange.Simulators.LTspice;

/// <summary>Reads LTspice's <c>.log</c> files, which are UTF-8 in recent versions and UTF-16 in older ones.</summary>
public static partial class LTspiceLog
{
    public const string SimulatorErrorCode = "ltspice.error";

    public static string ReadText(string path) => Decode(File.ReadAllBytes(path));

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

        var pairs = bytes.Length / 2;
        var zeroOdd = 0;
        for (var i = 1; i < bytes.Length; i += 2)
        {
            zeroOdd += bytes[i] == 0 ? 1 : 0;
        }

        return pairs > 0 && zeroOdd * 2 > pairs ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);
    }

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
            var match = LocatedMessage().Match(line.Trim());
            var file = match.Groups["file"].Value.Trim();

            // Split on both separators: the log may hold a Windows path on any OS (LTspice under Wine).
            var fileName = file[(file.LastIndexOfAny(['\\', '/']) + 1)..];
            if (!match.Success || !fileName.Equals(netlistFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lineNumber = int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture);
            var diagnostic = Diagnostic.Error(SimulatorErrorCode, $"LTspice: {match.Groups["message"].Value.Trim()}")
                .At(new SourceLocation(netlistFileName, lineNumber, 1));
            yield return sourceMap.OriginOfLine(lineNumber) is { } origin ? diagnostic.For(origin.Object) : diagnostic;
        }
    }

    // "<file>.net(12): message": a netlist, library or include file and a line number.
    [GeneratedRegex(@"^(?<file>[^()]+\.\w+)\((?<line>\d+)\):\s*(?<message>.+)$")]
    private static partial Regex LocatedMessage();
}
