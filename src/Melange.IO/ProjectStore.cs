using System.Collections.Immutable;
using System.Text;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.IO.Json;
using Melange.Schematic;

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

        foreach (var relative in content.SheetPaths)
        {
            var file = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!TryRead(file, SheetSerializer.Read, migrations, diagnostics, out var sheet))
            {
                continue;
            }

            if (document.FindSheet(sheet.Sheet.Id) is not null)
            {
                diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"{relative} has the same sheet id as another sheet.").At(new SourceLocation(file, 1, 1)));
                continue;
            }

            readOnly |= sheet.IsNewerVersion;
            document = document.AddSheet(sheet.Sheet);
            paths[sheet.Sheet.Id] = relative;
            preserved = preserved.Merge(sheet.Preserved);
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
            SheetPaths = paths.ToImmutable(),
            Preserved = preserved,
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
        var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;

        var paths = project.SheetPaths.ToBuilder();
        foreach (var sheet in project.Schematic.Sheets.Where(s => !paths.ContainsKey(s.Id)))
        {
            paths[sheet.Id] = NewSheetPath(sheet.Name, paths.Values);
        }

        foreach (var sheet in project.Schematic.Sheets)
        {
            var file = Path.Combine(folder, paths[sheet.Id].Replace('/', Path.DirectorySeparatorChar));
            WriteAtomically(file, SheetSerializer.Write(sheet, project.Preserved));
        }

        var content = new ProjectFileContent(
            project.Name,
            [.. project.Schematic.Sheets.Select(s => paths[s.Id])],
            project.Profiles,
            project.PreferredSimulator,
            project.Preserved,
            false);
        WriteAtomically(projectFile, ProjectSerializer.Write(content));

        // Forget paths of sheets that no longer exist.
        return project with { SheetPaths = paths.ToImmutable().RemoveRange(paths.Keys.Where(id => project.Schematic.FindSheet(id) is null)) };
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

        var path = $"sheets/{safe}{SheetExtension}";
        for (var n = 2; used.Contains(path); n++)
        {
            path = $"sheets/{safe}_{n}{SheetExtension}";
        }

        return path;
    }

    private static void WriteAtomically(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, file, overwrite: true);
    }
}
