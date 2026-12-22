using Melange.Simulation;

namespace Melange.Application;

/// <summary>A past run, as the run history lists it.</summary>
/// <param name="Info">What its <c>run.json</c> says.</param>
/// <param name="SizeInBytes">Bytes its folder takes on disk.</param>
public sealed record RunRecord(RunInfo Info, long SizeInBytes)
{
    public string Folder => Info.Folder;

    public string Profile => Info.Profile;
}

/// <summary>How a netlist element (one part) differs between two runs.</summary>
public enum ElementChange
{
    Added,
    Removed,
    Changed,
}

/// <summary>One line of a netlist diff.</summary>
/// <param name="Kind">' ' for a line in both, '-' for one only in the older run, '+' for one only in the newer.</param>
/// <param name="Text">The line.</param>
public readonly record struct DiffLine(char Kind, string Text);

/// <summary>What changed between two runs, read from their netlists.</summary>
/// <param name="Elements">Parts added, removed or changed, by netlist name, in netlist order.</param>
/// <param name="Settings">Analysis, sweep, measurement, option and directive lines added or removed.</param>
/// <param name="Diff">The whole netlist diff.</param>
public sealed record RunComparison(
    IReadOnlyList<(string Name, ElementChange Change)> Elements,
    IReadOnlyList<DiffLine> Settings,
    IReadOnlyList<DiffLine> Diff)
{
    /// <summary>The two runs simulated the same netlist (apart from its title line).</summary>
    public bool IsUnchanged => Elements.Count == 0 && Settings.Count == 0;
}

/// <summary>
/// The runs kept in a project's <c>.melange/runs</c> folder. Every run is kept until the user deletes it
/// (owner decision, M4); the history lists them with their size and compares one with the run before it.
/// </summary>
public static class RunHistory
{
    /// <summary>The project's run folder root.</summary>
    public static string RunsFolder(string projectFolder) => Path.Combine(projectFolder, ".melange", "runs");

    /// <summary>The finished runs, newest first. Folders without a readable <c>run.json</c> are left out.</summary>
    public static IReadOnlyList<RunRecord> List(string projectFolder)
    {
        ArgumentNullException.ThrowIfNull(projectFolder);
        var runs = RunsFolder(projectFolder);
        if (!Directory.Exists(runs))
        {
            return [];
        }

        return [.. Directory.EnumerateDirectories(runs)
            .Select(path => RunFolder.Open(path))
            .Select(folder => (folder, info: folder.ReadRunInfo()))
            .Where(r => r.info is not null)
            .Select(r => new RunRecord(r.info!, r.folder.SizeInBytes()))
            .OrderByDescending(r => r.Info.Started)
            .ThenByDescending(r => r.Folder, StringComparer.Ordinal)];
    }

    /// <summary>Bytes taken by all runs of the project, finished or not.</summary>
    public static long TotalSizeInBytes(string projectFolder)
    {
        ArgumentNullException.ThrowIfNull(projectFolder);
        var runs = RunsFolder(projectFolder);
        return Directory.Exists(runs) ? RunFolder.Open(runs).SizeInBytes() : 0;
    }

    /// <summary>The run of the same profile before <paramref name="run"/>, or null when it is the first.</summary>
    public static RunRecord? Previous(IReadOnlyList<RunRecord> history, RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(run);
        return history
            .Where(r => string.Equals(r.Profile, run.Profile, StringComparison.OrdinalIgnoreCase) && !ReferenceEquals(r, run) && r.Folder != run.Folder)
            .Where(r => r.Info.Started < run.Info.Started || r.Info.Started == run.Info.Started && string.CompareOrdinal(r.Folder, run.Folder) < 0)
            .MaxBy(r => (r.Info.Started, r.Folder));
    }

    /// <summary>Deletes a run's folder. Only folders inside the project's runs folder are deleted.</summary>
    public static void Delete(string projectFolder, RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(projectFolder);
        ArgumentNullException.ThrowIfNull(run);
        var runs = Path.GetFullPath(RunsFolder(projectFolder)) + Path.DirectorySeparatorChar;
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(run.Folder));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetDirectoryName(folder) + Path.DirectorySeparatorChar, runs, comparison))
        {
            throw new ArgumentException($"{run.Folder} is not a run of this project.", nameof(run));
        }

        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Compares the netlists of two runs; null when either netlist cannot be read.</summary>
    public static RunComparison? Compare(RunRecord older, RunRecord newer)
    {
        ArgumentNullException.ThrowIfNull(older);
        ArgumentNullException.ThrowIfNull(newer);
        try
        {
            return older.Info.Netlist is { } a && newer.Info.Netlist is { } b
                ? Compare(File.ReadAllText(a), File.ReadAllText(b))
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Compares two netlists. The title line (the first) is ignored, since it names the project.</summary>
    public static RunComparison Compare(string olderNetlist, string newerNetlist)
    {
        ArgumentNullException.ThrowIfNull(olderNetlist);
        ArgumentNullException.ThrowIfNull(newerNetlist);
        var before = Body(olderNetlist);
        var after = Body(newerNetlist);
        var diff = Diff(before, after);

        var oldElements = Elements(before);
        var newElements = Elements(after);
        var elements = new List<(string, ElementChange)>();
        foreach (var (name, line) in newElements)
        {
            if (!oldElements.TryGetValue(name, out var old))
            {
                elements.Add((name, ElementChange.Added));
            }
            else if (old != line)
            {
                elements.Add((name, ElementChange.Changed));
            }
        }

        elements.AddRange(oldElements.Keys.Where(name => !newElements.ContainsKey(name)).Select(name => (name, ElementChange.Removed)));

        var settings = diff.Where(d => d.Kind != ' ' && IsSetting(d.Text)).ToList();
        return new RunComparison(elements, settings, diff);
    }

    private static string[] Body(string netlist)
    {
        var lines = netlist.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        return lines.Length > 0 && lines[0].StartsWith('*') ? lines[1..] : lines;
    }

    private static bool IsSetting(string line) => line.TrimStart().StartsWith('.');

    /// <summary>Element lines by name, in order, those of a block's sheet after its name (<c>Filter:R1</c>); comments, continuations and dot cards are not elements.</summary>
    private static Dictionary<string, string> Elements(IEnumerable<string> lines)
    {
        var elements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var block = "";
        foreach (var line in lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('*') && !l.StartsWith('+')))
        {
            var words = line.Split([' ', '\t'], 3);
            if (!line.StartsWith('.'))
            {
                elements.TryAdd(block + words[0], line);
            }
            else if (words[0].Equals(".subckt", StringComparison.OrdinalIgnoreCase) && words.Length > 1)
            {
                block = words[1] + ":";
            }
            else if (words[0].Equals(".ends", StringComparison.OrdinalIgnoreCase))
            {
                block = "";
            }
        }

        return elements;
    }

    /// <summary>A line diff by longest common subsequence; netlists are small enough for the quadratic table.</summary>
    private static List<DiffLine> Diff(string[] a, string[] b)
    {
        var lengths = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = a[i] == b[j] ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var diff = new List<DiffLine>(a.Length + b.Length);
        int x = 0, y = 0;
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y])
            {
                diff.Add(new DiffLine(' ', a[x]));
                x++;
                y++;
            }
            else if (lengths[x + 1, y] >= lengths[x, y + 1])
            {
                diff.Add(new DiffLine('-', a[x++]));
            }
            else
            {
                diff.Add(new DiffLine('+', b[y++]));
            }
        }

        diff.AddRange(a[x..].Select(l => new DiffLine('-', l)));
        diff.AddRange(b[y..].Select(l => new DiffLine('+', l)));
        return diff;
    }
}
