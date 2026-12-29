using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Melange.Formats.LTspice;
using Melange.Formats.LTspice.Models;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.Symbols;

namespace Melange.Application.Models;

/// <summary>What importing a model file would do, or why it cannot be done.</summary>
/// <param name="File">The file that was chosen.</param>
/// <param name="Parts">The parts it adds, those to look at first in front.</param>
/// <param name="Copies">The files that are copied: the chosen one and those it includes.</param>
/// <param name="Conflicts">The names of files that would be replaced and have other contents.</param>
/// <param name="Problems">What was left out or will not work, in sentences.</param>
public sealed record ModelImport(
    string File,
    IReadOnlyList<PartInfo> Parts,
    IReadOnlyList<string> Copies,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> Problems)
{
    public bool CanImport => Parts.Count > 0;
}

/// <summary>
/// The <c>models</c> library: parts made of the SPICE model files the user imported, which are copied to one folder per
/// user (docs/architecture/03-schematic-model.md, "Component library sources"). Every subcircuit and every diode or
/// transistor model is a part, called <c>file/name</c> (<c>LM358.lib/LM358</c>). Thread-safe.
/// </summary>
public sealed class ImportedModels : ILibrarySource
{
    public const string SourceId = "models";

    /// <summary>The heading of parts that others in their file are made of.</summary>
    public const string BuildingBlocks = PartCategories.Imported + "/Building blocks";

    /// <summary>The extensions manufacturers give model files.</summary>
    public static IReadOnlyList<string> Extensions { get; } =
        [".lib", ".mod", ".sub", ".subckt", ".cir", ".ckt", ".mdl", ".model", ".spi", ".spice", ".sp", ".fam", ".inc", ".bjt", ".dio", ".jft", ".mos", ".txt"];

    private readonly ConcurrentDictionary<string, (long Length, DateTime Modified, Content Content)> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="folder">Where the files are kept; it need not exist yet.</param>
    public ImportedModels(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Folder = Path.GetFullPath(folder);
    }

    public string Folder { get; }

    public string Id => SourceId;

    public string DisplayName => "Imported";

    public IReadOnlyList<PartInfo>? ImmediateParts => null;

    /// <summary>Whether a file is one to import, by its name. Text files are left out: they can be anything.</summary>
    public static bool IsModelFile(string path) =>
        Path.GetExtension(path) is var extension && !extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) && Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

    /// <summary>The name of the file a part comes from.</summary>
    public static string FileOf(PartInfo part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return part.Name.Split('/')[0];
    }

    public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        if (!Directory.Exists(Folder))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(Folder).Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Load(Path.GetFileName(file)) is { Parts.Count: > 0 } content)
            {
                yield return content.Parts;
            }
        }
    }

    public ComponentDefinition? LoadDefinition(string name) => Find(name)?.Definition;

    public SymbolDefinition? LoadSymbol(string name) => Find(name)?.Symbol;

    /// <summary>
    /// Reads a file and says what importing it would do; nothing is written. Throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when it cannot be read.
    /// </summary>
    public ModelImport Prepare(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        var main = Content.Read(path);
        var problems = new List<string>();
        if (main.Library.IsEncrypted && main.Parts.Count == 0)
        {
            return new ModelImport(path, [], [], [], ["It is encrypted, and its header does not say which parts and pins it has. LTspice can still use it with a symbol of its own."]);
        }

        foreach (var reason in main.Library.Subcircuits.Where(s => s.Unsupported is not null).GroupBy(s => s.Unsupported!))
        {
            problems.Add($"{Some([.. reason.Select(s => s.Name)])} left out: {reason.Key}.");
        }

        // Included files come along, as long as they are next to this one.
        var (included, absent) = IncludedBy(path);
        if (absent.Count > 0)
        {
            problems.Add($"It includes {Names(absent)}, which {(absent.Count == 1 ? "is" : "are")} not next to it. Put {(absent.Count == 1 ? "that file" : "those files")} there and import again.");
        }

        var copies = new List<string> { path };
        copies.AddRange(included);
        var defined = copies.SelectMany(c => ReadLibrary(c).Defined).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // With an include missing, what else is missing follows from that.
        if (main.Parts.Count > 0 && absent.Count == 0)
        {
            var missing = main.Library.Subcircuits.Where(s => s.Unsupported is null).SelectMany(s => s.Uses).Where(u => !defined.Contains(u)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (missing.Count > 0)
            {
                problems.Add($"Parts of it need {Names(missing)}, which it does not have. They will not simulate without it.");
            }
        }

        if (main.Parts.Count == 0 && problems.Count == 0)
        {
            problems.Add("It has no subcircuits, and no diode or transistor models.");
        }

        var conflicts = copies.Select(c => (From: c, To: Path.Combine(Folder, Path.GetFileName(c))))
            .Where(c => !SamePath(c.From, c.To) && File.Exists(c.To) && !File.ReadAllBytes(c.From).AsSpan().SequenceEqual(File.ReadAllBytes(c.To)))
            .Select(c => Path.GetFileName(c.To));
        return new ModelImport(path, [.. main.Parts.OrderBy(p => p.Category == BuildingBlocks ? 1 : 0)], copies, [.. conflicts], problems);

        string Some(IReadOnlyList<string> names) => names.Count == 1 ? $"{names[0]} was" : names.Count <= 3 ? $"{Names(names)} were" : $"{names.Count} parts were";
        static string Names(IReadOnlyList<string> names) => names.Count switch
        {
            1 => names[0],
            <= 3 => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
            _ => $"{names[0]}, {names[1]} and {names.Count - 2} more",
        };
    }

    /// <summary>Copies the files of a prepared import, replacing those with the same names. Scan the library again afterwards.</summary>
    public void Import(ModelImport import)
    {
        ArgumentNullException.ThrowIfNull(import);
        if (!import.CanImport)
        {
            throw new ArgumentException($"{import.File} has no parts to import.", nameof(import));
        }

        Directory.CreateDirectory(Folder);

        // The chosen file comes last: when one fails, there are no parts that lack their other files.
        foreach (var from in import.Copies.Reverse())
        {
            var to = Path.Combine(Folder, Path.GetFileName(from));
            if (!SamePath(from, to))
            {
                Export.OutputFile.Write(to, stream => stream.Write(File.ReadAllBytes(from)));
            }
        }

        // Also files that did not change themselves may include one that did.
        _files.Clear();
    }

    /// <summary>Deletes Melange's copy of an imported file; its parts are gone after the next scan.</summary>
    public void Remove(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (PathOf(fileName) is { } path)
        {
            File.Delete(path);
            _files.Clear();
        }
    }

    private static ModelLibrary ReadLibrary(string path) => ModelLibraryReader.Read(LTspiceText.Decode(File.ReadAllBytes(path)), path);

    /// <summary>
    /// The files that a model file includes, also through others, as far as they are next to it; and the names of those
    /// that are not there.
    /// </summary>
    private static (IReadOnlyList<string> Files, IReadOnlyList<string> Missing) IncludedBy(string path)
    {
        var files = new List<string> { path };
        var missing = new List<string>();
        for (var i = 0; i < files.Count; i++)
        {
            foreach (var include in ReadLibrary(files[i]).Includes)
            {
                // Only a plain name: where a path leads depends on the computer it was written on.
                var file = include == Path.GetFileName(include) && !include.Contains('\\', StringComparison.Ordinal) ? Path.Combine(Path.GetDirectoryName(path)!, include) : null;
                if (file is null || !File.Exists(file))
                {
                    missing.Add(include);
                }
                else if (!files.Contains(file, StringComparer.OrdinalIgnoreCase))
                {
                    files.Add(file);
                }
            }
        }

        return (files[1..], [.. missing.Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    private ModelPart? Find(string name)
    {
        var slash = name.IndexOf('/', StringComparison.Ordinal);
        return slash <= 0 ? null : Load(name[..slash])?.Find(name);
    }

    private Content? Load(string fileName)
    {
        if (PathOf(fileName) is not { } path || !Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return null;
        }

        if (_files.TryGetValue(fileName, out var known) && known.Length == info.Length && known.Modified == info.LastWriteTimeUtc)
        {
            return known.Content;
        }

        try
        {
            var content = Content.Read(path);
            _files[fileName] = (info.Length, info.LastWriteTimeUtc, content);
            return content;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // One file that cannot be read does not take the others along.
            return null;
        }
    }

    /// <summary>The path of a file in the folder; null for a name that would leave it.</summary>
    private string? PathOf(string fileName) =>
        fileName is "" or "." or ".." || fileName != Path.GetFileName(fileName) || fileName.Contains('\\', StringComparison.Ordinal) || fileName.Contains(':', StringComparison.Ordinal)
            ? null
            : Path.Combine(Folder, fileName);

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>The parts of one file.</summary>
    private sealed class Content
    {
        // Some files have a model for every bin or corner of one part; past this many they get a heading of their own.
        private const int FewParts = 5;

        private readonly Dictionary<string, ModelPart> _parts = new(StringComparer.OrdinalIgnoreCase);

        private Content(ModelLibrary library, string path, IReadOnlyList<ModelLibrary> included)
        {
            Library = library;
            var extract = new ModelExtract([library, .. included]);
            var file = Path.GetFileName(path);
            var used = library.Subcircuits.SelectMany(s => s.Uses.Where(u => !u.Equals(s.Name, StringComparison.OrdinalIgnoreCase))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var parts = new List<(string Name, ModelPart Part, string? Maker, bool IsBlock)>();
            foreach (var subcircuit in library.Subcircuits.Where(s => s.Unsupported is null))
            {
                var name = NameFor(subcircuit.Name);
                var part = library.IsEncrypted ? ModelPart.Of(subcircuit, name, null, path) : ModelPart.Of(subcircuit, name, () => extract.Subcircuit(subcircuit));
                _parts[name] = part;
                parts.Add((name, part, null, used.Contains(subcircuit.Name)));
            }

            // In a file with subcircuits, the models outside of them are usually what those are made of.
            foreach (var model in library.Models)
            {
                var name = NameFor(model.Name);
                if (ModelPart.Of(model, name, () => extract.Model(model.Name)) is { } part)
                {
                    _parts[name] = part;
                    parts.Add((name, part, model.Manufacturer, library.Subcircuits.Count > 0));
                }
            }

            var heading = parts.Count(p => !p.IsBlock) > FewParts ? $"{PartCategories.Imported}/{file}" : PartCategories.Imported;
            Parts = [.. parts.Select(p => new PartInfo(SourceId, p.Name, string.Join(" · ", new[] { p.Part.Kind, p.Maker, file }.Where(t => !string.IsNullOrEmpty(t))), p.IsBlock ? BuildingBlocks : heading))];

            // The part after the last slash is the title, and names such as LM358/NS have one.
            string NameFor(string name)
            {
                var wanted = $"{file}/{name.Replace('/', '-')}";
                var free = wanted;
                for (var n = 2; _parts.ContainsKey(free); n++)
                {
                    free = $"{wanted} ({n})";
                }

                return free;
            }
        }

        public ModelLibrary Library { get; }

        public IReadOnlyList<PartInfo> Parts { get; }

        public static Content Read(string path) => new(ReadLibrary(path), path, [.. IncludedBy(path).Files.Select(ReadLibrary)]);

        public ModelPart? Find(string name) => _parts.GetValueOrDefault(name);
    }
}
