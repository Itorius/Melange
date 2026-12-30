using System.Text.RegularExpressions;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// Finds text with which a netlist would do more than describe a circuit. ngspice runs the commands of a <c>.control</c> section
/// and of <c>*#</c> lines, a shell among them, also in batch mode, and some of its digital models start programs or load
/// native code. A project or a model from someone else must not be able to do that by being simulated.
/// </summary>
public static partial class NgspiceSafety
{
    private const int MaxFiles = 200;

    /// <summary>What a text would run, in words that end a sentence; null when it is only a circuit.</summary>
    public static string? Problem(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Commands().IsMatch(text) ? "has ngspice commands (.control or *#), which can start programs"
            : Programs().Match(text) is { Success: true } match ? $"uses {match.Value}, which starts a program"
            : null;
    }

    /// <summary>
    /// The first problem in the files a netlist includes, and in those they include. Files that cannot be read are left to
    /// ngspice, which reports them.
    /// </summary>
    /// <param name="text">The netlist.</param>
    /// <param name="folder">The folder ngspice runs in.</param>
    public static string? ProblemInFiles(string text, string folder)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(folder);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var open = new Queue<(string Text, string Folder)>([(text, folder)]);
        while (open.TryDequeue(out var next))
        {
            foreach (var path in Included(next.Text).SelectMany(f => new[] { next.Folder, folder }.Select(from => Resolve(from, f))).OfType<string>().Where(File.Exists))
            {
                if (!seen.Add(path))
                {
                    continue;
                }

                if (seen.Count > MaxFiles)
                {
                    return $"The netlist includes more than {MaxFiles} files.";
                }

                string content;
                try
                {
                    content = File.ReadAllText(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (Problem(content) is { } problem)
                {
                    return $"{path} {problem}. Melange does not run it.";
                }

                open.Enqueue((content, Path.GetDirectoryName(path) ?? folder));
            }
        }

        return null;
    }

    private static IEnumerable<string> Included(string text) =>
        Include().Matches(text).Select(m => m.Groups["quoted"].Success ? m.Groups["quoted"].Value : m.Groups["plain"].Value);

    private static string? Resolve(string folder, string file)
    {
        try
        {
            if (file.StartsWith("~/", StringComparison.Ordinal))
            {
                file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), file[2..]);
            }

            return Path.GetFullPath(Path.Combine(folder, file));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^\s*(\.control\b|\*#)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Commands();

    [GeneratedRegex(@"\bd_(process|cosim)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Programs();

    [GeneratedRegex(@"^\s*\.(include|inc|lib)\s+(""(?<quoted>[^""\r\n]+)""|'(?<quoted>[^'\r\n]+)'|(?<plain>\S+))", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Include();
}
