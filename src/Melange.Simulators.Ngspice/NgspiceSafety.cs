using System.Text.RegularExpressions;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// Finds text with which a netlist would do more than describe a circuit. ngspice runs the commands of a <c>.control</c> section
/// and of <c>*#</c> lines, a shell among them, also in batch mode, and some of its digital models start programs or load
/// native code. A project or a model from someone else must not be able to do that by being simulated. The code blocks of a run are
/// the exception: the user has agreed to those, and only the lines that Melange writes for them pass.
/// </summary>
public static partial class NgspiceSafety
{
    private const int MaxFiles = 200;

    /// <summary>What a text would run, in words that end a sentence; null when it is only a circuit.</summary>
    /// <param name="text">The text.</param>
    /// <param name="libraries">The files of the code blocks that the run has.</param>
    public static string? Problem(string text, IReadOnlyCollection<string>? libraries = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Commands().IsMatch(text) ? "has ngspice commands (.control or *#), which can start programs"
            : Programs().Match(libraries is { Count: > 0 } ? CodeBlock().Replace(text, m => libraries.Contains(m.Groups["file"].Value) ? "" : m.Value) : text) is { Success: true } match ? $"uses {match.Value}, which starts a program"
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

    // The whole line as CodeBlockUses writes it.
    [GeneratedRegex(@"^\.model melange_code_\S+ d_cosim\(simulation=""\./(?<file>melange_code_\d+\.so)"" delay=[^""\n]* irreversible=[^""\s]+( sim_args=\[(""[^""\n]*"" ?)+\])?\)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"\bd_(process|cosim)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Programs();

    [GeneratedRegex(@"^\s*\.(include|inc|lib)\s+(""(?<quoted>[^""\r\n]+)""|'(?<quoted>[^'\r\n]+)'|(?<plain>\S+))", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Include();
}
