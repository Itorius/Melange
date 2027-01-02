using System.Collections.Immutable;
using System.Text;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.IO.Json;
using Melange.Library;
using Melange.Library.CodeBlocks;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;

namespace Melange.IO;

/// <summary>The result of opening a project.</summary>
/// <param name="Project">The project, or null when it could not be read.</param>
/// <param name="Diagnostics">Problems found while reading.</param>
/// <param name="IsReadOnly">A file is newer than this version of Melange knows; saving would lose data.</param>
public sealed record ProjectLoadResult(Project? Project, IReadOnlyList<Diagnostic> Diagnostics, bool IsReadOnly);

/// <summary>Opens and saves a project folder: the <c>.mproj</c> file, one <c>.msch</c> file per sheet, a SPICE file with the project's models and one <c>.mpart</c> file per part of its own.</summary>
public static class ProjectStore
{
    public const string ProjectExtension = ".mproj";
    public const string SheetExtension = ".msch";
    public const string MovedDefinitionsCode = "io.moved-definitions";
    public const string IgnoredTextCode = "io.ignored-text";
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
            if (ResolvePath(folder, relative) is not { } file)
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

        var modelsPath = content.ModelsPath;
        if (modelsPath is not null)
        {
            document = document with { Models = LoadModels(folder, ref modelsPath, diagnostics) };
        }

        var partPaths = LoadParts(folder, content.PartPaths, diagnostics, ref document, ref readOnly);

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

        if (!readOnly && new MoveDefinitions().Move(document) is { IsEmpty: false } moved)
        {
            document = moved.Document;
            diagnostics.Add(Diagnostic.Info(MovedDefinitionsCode, Describe(moved)));
        }

        if (ReadCode(folder) is { } code)
        {
            document = document with { Code = code };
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
            ModelsPath = modelsPath,
            PartPaths = partPaths,
            Preserved = preserved,
            IsReadOnly = readOnly,
        };
        return new ProjectLoadResult(project, diagnostics.ToList(), readOnly);
    }

    /// <summary>What was moved off the schematic, for the user.</summary>
    public static string Describe(DefinitionMove move)
    {
        ArgumentNullException.ThrowIfNull(move);
        var parts = new List<string>();
        if (!move.Parameters.IsEmpty)
        {
            parts.Add($"{(move.Parameters.Length == 1 ? "The parameter" : "The parameters")} {string.Join(", ", move.Parameters.Distinct(StringComparer.OrdinalIgnoreCase))} {(move.Parameters.Length == 1 ? "is" : "are")} now in the Inspector, when nothing is selected.");
        }

        if (!move.Models.IsEmpty)
        {
            parts.Add($"{(move.Models.Length == 1 ? "The model" : "The models")} {string.Join(", ", move.Models.Distinct(StringComparer.OrdinalIgnoreCase))} {(move.Models.Length == 1 ? "is" : "are")} now in the Library, under Project parts.");
        }

        if (!move.Couplings.IsEmpty)
        {
            parts.Add($"{(move.Couplings.Length == 1 ? "The coupling" : "The couplings")} {string.Join(", ", move.Couplings)} {(move.Couplings.Length == 1 ? "is" : "are")} now in the Inspector, when an inductor of it is selected.");
        }

        return string.Join(' ', parts);
    }

    /// <summary>The models of the library file. <paramref name="path"/> becomes null when it has none, so that it is not written over.</summary>
    private static ImmutableList<ProjectModel> LoadModels(string folder, ref string? path, DiagnosticCollector diagnostics)
    {
        if (ResolvePath(folder, path!) is not { } file)
        {
            diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"The path of the models '{path}' must be relative and inside the project folder."));
            return [];
        }

        if (!TryRead(file, (text, _) => (ProjectModel.Read(text, out var rest), rest), null, diagnostics, out var read))
        {
            return [];
        }

        var (models, other) = read;
        var twice = models.GroupBy(m => (m.IsSubcircuit, m.Name.ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
        {
            diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"{path} defines {twice.First().Name} twice.").At(new SourceLocation(file, 1, 1)));
            return [];
        }

        if (models.IsEmpty)
        {
            if (other.Length > 0)
            {
                diagnostics.Add(Diagnostic.Warning(IgnoredTextCode, $"{path} has no .model or .subckt, so it is left alone.").At(new SourceLocation(file, 1, 1)));
            }

            path = null;
            return [];
        }

        // Someone may have added other lines to the file, such as a function the models use. They stay with the first model.
        return other.Length == 0 ? models : models.SetItem(0, models[0] with { Text = other + "\n" + models[0].Text });
    }

    /// <summary>Reads the project's own parts into <paramref name="document"/>, and gives the file of each.</summary>
    private static ImmutableDictionary<string, string> LoadParts(string folder, ImmutableArray<string> files, DiagnosticCollector diagnostics, ref SchematicDocument document, ref bool readOnly)
    {
        var parts = ImmutableList.CreateBuilder<ProjectPart>();
        var paths = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in files)
        {
            if (ResolvePath(folder, relative) is not { } file)
            {
                diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"The path of the part '{relative}' must be relative and inside the project folder."));
                continue;
            }

            if (!TryRead(file, (text, _) => (Text: text, Read: PartFile.Read(text)), null, diagnostics, out var found))
            {
                continue;
            }

            readOnly |= found.Read.IsNewerVersion;
            if (found.Read.Part is not { } part || !ComponentRef.TryParse(part.Reference, out var reference))
            {
                diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"{relative}: {found.Read.Problem ?? "the part has no valid reference."}").At(new SourceLocation(file, 1, 1)));
            }
            else if (!paths.TryAdd(part.Reference, relative))
            {
                diagnostics.Add(Diagnostic.Error(InvalidFileCode, $"{relative} has the part {part.Reference}, which {paths[part.Reference]} has too.").At(new SourceLocation(file, 1, 1)));
            }
            else
            {
                parts.Add(new ProjectPart(reference, found.Text));
            }
        }

        document = document with { Parts = parts.ToImmutable() };
        return paths.ToImmutable();
    }

    /// <summary>Where a project has the sources of its code blocks.</summary>
    public const string CodeFolder = "library/code";

    private const int MaxCodeFiles = 500;
    private const long MaxCodeSize = 2 * 1024 * 1024;
    private static readonly string[] CodeExtensions = [".cpp", ".cc", ".cxx", ".c", ".h", ".hpp", ".hxx", ".v", ".sv", ".vh", ".svh"];

    /// <summary>
    /// The sources in a project folder, in the order of their names, which are relative to <see cref="CodeFolder"/>. They are files that the user edits
    /// with other programs, so they are found here and not listed in the project file. Null when they can't be read now, such as while an editor saves.
    /// </summary>
    public static ImmutableList<CodeFile>? ReadCode(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var root = CodePath(folder, "");
        if (!Directory.Exists(root))
        {
            return [];
        }

        try
        {
            return
            [
                .. Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4 })
                    .Where(f => CodeExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .Select(f => (File: f, Name: Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/')))
                    .Where(f => !f.Name.Equals(CodeBlock.HeaderName, StringComparison.OrdinalIgnoreCase) && !f.Name.Any(c => c is '"' or '\\' || char.IsControl(c)) && new FileInfo(f.File).Length <= MaxCodeSize)
                    .OrderBy(f => f.Name, StringComparer.Ordinal)
                    .Take(MaxCodeFiles)
                    .Select(f => new CodeFile(f.Name, File.ReadAllText(f.File, Encoding.UTF8))),
            ];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The path of a source in a project folder.</summary>
    public static string CodePath(string folder, string name) => Path.Combine(Path.GetFullPath(folder), CodeFolder.Replace('/', Path.DirectorySeparatorChar), name.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Writes the header that sources include beside them, as it is in this version, so that an editor knows it.</summary>
    public static void WriteCodeHeader(string folder) => WriteAll([(CodePath(folder, CodeBlock.HeaderName), CodeBlock.Header)]);

    /// <summary>Writes sources into a project folder, with the header that those in C++ include beside them so that an editor knows it.</summary>
    public static void WriteCode(string folder, IReadOnlyCollection<CodeFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count > 0)
        {
            IEnumerable<CodeFile> header = files.Any(f => CodeBlock.IsSourceName(f.Name) && !CodeBlock.IsVerilogName(f.Name)) ? [new(CodeBlock.HeaderName, CodeBlock.Header)] : [];
            WriteAll([.. header.Concat(files).Select(f => (CodePath(folder, f.Name), f.Text))]);
        }
    }

    /// <summary>
    /// Writes the project file and every sheet. Sheets without a path get one under
    /// <c>sheets/</c>. Files are replaced atomically. Returns the project with its sheet paths.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="projectFile">Where to.</param>
    /// <param name="withCode">Whether to write the sources of code blocks too. In the project's own folder they are the user's files and stay as they are.</param>
    public static Project Save(Project project, string projectFile, bool withCode = true)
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
            paths[sheet.Id] = NewPath("sheets", sheet.Name, "sheet", SheetExtension, paths.Values);
        }

        // Write every file to a temporary name first, then move them all into place, so a failure
        // part way leaves the old files and no debris.
        var writes = new List<(string File, string Text)>();
        foreach (var sheet in project.Schematic.Sheets)
        {
            var file = ResolvePath(folder, paths[sheet.Id])
                ?? throw new InvalidOperationException($"Sheet path '{paths[sheet.Id]}' must be relative and inside the project folder.");
            writes.Add((file, SheetSerializer.Write(sheet, project.Preserved)));
        }

        var modelsPath = project.Schematic.Models.IsEmpty ? null : project.ModelsPath ?? ModelsPathIn(projectFile) ?? NewModelsPath(folder);
        if (modelsPath is not null)
        {
            var file = ResolvePath(folder, modelsPath) ?? throw new InvalidOperationException($"The path of the models '{modelsPath}' must be relative and inside the project folder.");
            writes.Add((file, ProjectModel.Write(project.Schematic.Models)));
        }

        var partPaths = project.PartPaths.ToBuilder();
        foreach (var part in project.Schematic.Parts)
        {
            var reference = part.Reference.ToString();
            if (!partPaths.ContainsKey(reference))
            {
                partPaths[reference] = NewPath("library/parts", part.Reference.Name[(part.Reference.Name.LastIndexOf('/') + 1)..], "part", PartFile.Extension, partPaths.Values);
            }

            var file = ResolvePath(folder, partPaths[reference]) ?? throw new InvalidOperationException($"The path of the part '{partPaths[reference]}' must be relative and inside the project folder.");
            writes.Add((file, part.Text));
        }

        var content = new ProjectFileContent(
            project.Name,
            [.. project.Schematic.Sheets.Select(s => paths[s.Id])],
            project.Profiles,
            project.PreferredSimulator,
            project.Preserved,
            false)
        {
            ModelsPath = modelsPath,
            PartPaths = [.. project.Schematic.Parts.Select(p => partPaths[p.Reference.ToString()])],
            ActiveProfile = project.ActiveProfile,
            // Layouts of removed profiles are kept for undo, not saved.
            PlotLayouts = project.PlotLayouts.RemoveRange(project.PlotLayouts.Keys.Where(k => project.FindProfile(k) is null)),
            Expressions = project.Expressions,
            ResultFiles = [.. project.ResultFiles.Select(f => Path.GetRelativePath(folder, f).Replace(Path.DirectorySeparatorChar, '/'))],
        };
        writes.Add((projectFile, ProjectSerializer.Write(content)));
        WriteAll(writes);
        if (withCode)
        {
            WriteCode(folder, project.Schematic.Code);
        }

        // Forget paths of sheets and parts that no longer exist.
        return project with
        {
            ModelsPath = modelsPath ?? project.ModelsPath,
            PartPaths = partPaths.ToImmutable().RemoveRange(partPaths.Keys.Where(r => !project.Schematic.Parts.Exists(p => p.Is(r)))),
            SheetPaths = paths.ToImmutable().RemoveRange(paths.Keys.Where(id => project.Schematic.FindSheet(id) is null)),
        };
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

    /// <summary>The full path of a file of the project, or null when the path is absolute or leaves the project folder.</summary>
    private static string? ResolvePath(string folder, string relative)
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

    /// <summary>Where the project file that is about to be replaced has its models, such as that of an earlier autosave.</summary>
    private static string? ModelsPathIn(string projectFile)
    {
        try
        {
            return File.Exists(projectFile) ? ProjectSerializer.Read(File.ReadAllText(projectFile, Encoding.UTF8)).ModelsPath : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidFileException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    /// <summary>A place for the models. A file that is there already is somebody's own, so it is not taken.</summary>
    private static string NewModelsPath(string folder)
    {
        var path = "library/models.lib";
        for (var n = 2; File.Exists(ResolvePath(folder, path)); n++)
        {
            path = $"library/models_{n}.lib";
        }

        return path;
    }

    private static string NewPath(string folder, string name, string otherwise, string extension, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string([.. name.Trim().Select(c => invalid.Contains(c) || c is '/' or '\\' || char.IsWhiteSpace(c) ? '_' : char.ToLowerInvariant(c))]);
        if (safe.Length == 0 || safe.Trim('.', '_').Length == 0)
        {
            safe = otherwise;
        }

        if (ReservedNames.Contains(safe))
        {
            safe += "_";
        }

        var path = $"{folder}/{safe}{extension}";
        for (var n = 2; used.Contains(path); n++)
        {
            path = $"{folder}/{safe}_{n}{extension}";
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
