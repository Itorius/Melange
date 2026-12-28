using System.Collections.Immutable;
using System.Text;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.IO.Json;
using Melange.Schematic;
using Melange.Schematic.Hierarchy;

namespace Melange.IO;

/// <summary>The result of opening a project.</summary>
/// <param name="Project">The project, or null when it could not be read.</param>
/// <param name="Diagnostics">Problems found while reading.</param>
/// <param name="IsReadOnly">A file is newer than this version of Melange knows; saving would lose data.</param>
public sealed record ProjectLoadResult(Project? Project, IReadOnlyList<Diagnostic> Diagnostics, bool IsReadOnly);

/// <summary>Opens and saves a project folder: the <c>.mproj</c> file and one <c>.msch</c> file per sheet.</summary>
public static class ProjectStore
{
    public const string ProjectExtension = ".mproj";
    public const string SheetExtension = ".msch";
    public const string InvalidFileCode = "io.invalid-file";
    public const string MissingFileCode = "io.missing-file";
    public const string NewerVersionCode = "io.newer-version";
    public const string DuplicateDesignatorCode = "io.duplicate-designator";

    public static ProjectLoadResult Load(string projectFile, MigrationChain? migrations = null)
    {
        ArgumentNullException.ThrowIfNull(projectFile);
        var diagnostics = new DiagnosticCollector();
        var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;

        if (!TryRead(projectFile, ProjectSerializer.Read, migrations, diagnostics, out var content))
        {
            return new ProjectLoadResult(null, diagnostics.ToList(), false);
        }

        var readOnly = content.IsNewerVersion;
        var preserved = content.Preserved;
        var document = SchematicDocument.Empty;
        var paths = ImmutableDictionary.CreateBuilder<ObjectId, string>();

        var ids = new HashSet<ObjectId>();
        foreach (var relative in content.SheetPaths)
        {
            if (ResolveSheetPath(folder, relative) is not { } file)
            {
                diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"Sheet path '{relative}' must be relative and inside the project folder.").At(new SourceLocation(projectFile, 1, 1)));
                continue;
            }

            if (!TryRead(file, SheetSerializer.Read, migrations, diagnostics, out var sheet))
            {
                continue;
            }

            var clash = sheet.Sheet.Objects.Keys.Prepend(sheet.Sheet.Id).FirstOrDefault(id => !ids.Add(id));
            if (!clash.IsEmpty)
            {
                diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"{relative} uses the id {clash}, which another sheet already uses.").At(new SourceLocation(file, 1, 1)));
                continue;
            }

            readOnly |= sheet.IsNewerVersion;
            document = document.AddSheet(sheet.Sheet);
            paths[sheet.Sheet.Id] = relative;
            preserved = preserved.Merge(sheet.Preserved);
        }

        foreach (var group in SheetHierarchy.Of(document).DesignatorScopes.SelectMany(s => s.GroupBy(c => c.Designator, StringComparer.OrdinalIgnoreCase)).Where(g => g.Count() > 1))
        {
            diagnostics.Add(Diagnostic.Warning(DuplicateDesignatorCode, $"The designator {group.Key} is used {group.Count()} times.").For([.. group.Select(c => c.Id)]));
        }

        if (readOnly)
        {
            diagnostics.Add(Diagnostic.Warning(NewerVersionCode, "This project was saved by a newer version of Melange. It is open read-only so that nothing is lost."));
        }

        if (diagnostics.HasErrors)
        {
            return new ProjectLoadResult(null, diagnostics.ToList(), readOnly);
        }

        var project = new Project(content.Name)
        {
            Schematic = document,
            Profiles = content.Profiles,
            PreferredSimulator = content.PreferredSimulator,
            ActiveProfile = content.ActiveProfile,
            PlotLayouts = content.PlotLayouts,
            Expressions = content.Expressions,
            ResultFiles = [.. content.ResultFiles.Select(f => FullResultPath(folder, f)).OfType<string>()],
            SheetPaths = paths.ToImmutable(),
            Preserved = preserved,
            IsReadOnly = readOnly,
        };
        return new ProjectLoadResult(project, diagnostics.ToList(), readOnly);
    }

    /// <summary>
    /// Writes the project file and every sheet. Sheets without a path get one under
    /// <c>sheets/</c>. Files are replaced atomically. Returns the project with its sheet paths.
    /// </summary>
    public static Project Save(Project project, string projectFile)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(projectFile);
        if (project.IsReadOnly)
        {
            throw new InvalidOperationException("This project was saved by a newer version of Melange and is read-only.");
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;

        var paths = project.SheetPaths.ToBuilder();
        foreach (var sheet in project.Schematic.Sheets.Where(s => !paths.ContainsKey(s.Id)))
        {
            paths[sheet.Id] = NewSheetPath(sheet.Name, paths.Values);
        }

        // Write every file to a temporary name first, then move them all into place, so a failure
        // part way leaves the old files and no debris.
        var writes = new List<(string File, string Text)>();
        foreach (var sheet in project.Schematic.Sheets)
        {
            var file = ResolveSheetPath(folder, paths[sheet.Id])
                ?? throw new InvalidOperationException($"Sheet path '{paths[sheet.Id]}' must be relative and inside the project folder.");
            writes.Add((file, SheetSerializer.Write(sheet, project.Preserved)));
        }

        var content = new ProjectFileContent(
            project.Name,
            [.. project.Schematic.Sheets.Select(s => paths[s.Id])],
            project.Profiles,
            project.PreferredSimulator,
            project.Preserved,
            false)
        {
            ActiveProfile = project.ActiveProfile,
            // Layouts of removed profiles are kept for undo, not saved.
            PlotLayouts = project.PlotLayouts.RemoveRange(project.PlotLayouts.Keys.Where(k => project.FindProfile(k) is null)),
            Expressions = project.Expressions,
            ResultFiles = [.. project.ResultFiles.Select(f => Path.GetRelativePath(folder, f).Replace(Path.DirectorySeparatorChar, '/'))],
        };
        writes.Add((projectFile, ProjectSerializer.Write(content)));
        WriteAll(writes);

        // Forget paths of sheets that no longer exist.
        return project with { SheetPaths = paths.ToImmutable().RemoveRange(paths.Keys.Where(id => project.Schematic.FindSheet(id) is null)) };
    }

    /// <summary>The full path of a kept result file, which may be anywhere; null when it is not a path here (of another system, say).</summary>
    private static string? FullResultPath(string folder, string file)
    {
        try
        {
            return Path.GetFullPath(Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The full path of a sheet, or null when the path is absolute or leaves the project folder.</summary>
    private static string? ResolveSheetPath(string folder, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':', StringComparison.Ordinal) ||
            relative.Split('/', '\\').Any(part => part is ".." or "."))
        {
            return null;
        }

        var root = Path.GetFullPath(folder);
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? full : null;
    }

    private static bool TryRead<T>(string file, Func<string, MigrationChain?, T> read, MigrationChain? migrations, DiagnosticCollector diagnostics, out T result)
    {
        result = default!;
        string text;
        try
        {
            text = File.ReadAllText(file, Encoding.UTF8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var code = e is FileNotFoundException or DirectoryNotFoundException ? MissingFileCode : InvalidFileCode;
            diagnostics.Add(Diagnostic.Error(code, $"Cannot read {file}: {e.Message}").At(new SourceLocation(file, 1, 1)));
            return false;
        }

        try
        {
            result = read(text, migrations);
            return true;
        }
        catch (InvalidFileException e)
        {
            diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"{Path.GetFileName(file)} at {e.JsonPath}: {e.Message}").At(new SourceLocation(file, 1, 1)));
            return false;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException)
        {
            // A value the model rejects; the readers check most of these, this keeps Load from crashing on the rest.
            diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"{Path.GetFileName(file)}: {e.Message}").At(new SourceLocation(file, 1, 1)));
            return false;
        }
    }

    private static string NewSheetPath(string name, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string([.. name.Trim().Select(c => invalid.Contains(c) || c is '/' or '\\' || char.IsWhiteSpace(c) ? '_' : char.ToLowerInvariant(c))]);
        if (safe.Length == 0 || safe.Trim('.', '_').Length == 0)
        {
            safe = "sheet";
        }

        if (ReservedNames.Contains(safe))
        {
            safe += "_";
        }

        var path = $"sheets/{safe}{SheetExtension}";
        for (var n = 2; used.Contains(path); n++)
        {
            path = $"sheets/{safe}_{n}{SheetExtension}";
        }

        return path;
    }

    // Windows device names cannot be file names, with or without an extension.
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    private static void WriteAll(IReadOnlyList<(string File, string Text)> writes)
    {
        var temps = new List<string>();
        try
        {
            foreach (var (file, text) in writes)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
                var temp = file + ".tmp";
                temps.Add(temp);
                File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            foreach (var (file, _) in writes)
            {
                File.Move(file + ".tmp", file, overwrite: true);
            }
        }
        finally
        {
            foreach (var temp in temps.Where(File.Exists))
            {
                File.Delete(temp);
            }
        }
    }
}
