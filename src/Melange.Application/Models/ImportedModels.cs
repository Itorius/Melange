using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Melange.Formats.LTspice;
using Melange.Formats.LTspice.Models;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.Symbols;
using Melange.Library.VerilogA;
using Melange.Simulation;
using Melange.Simulation.VerilogA;

namespace Melange.Application.Models;

/// <summary>What a model file has to offer.</summary>
/// <param name="Parts">Its parts, those to look at first in front.</param>
/// <param name="Problems">What was left out or will not work, in sentences.</param>
public sealed record ModelFileCheck(IReadOnlyList<PartInfo> Parts, IReadOnlyList<string> Problems);

/// <summary>What a scan found in one of the user's files or folders.</summary>
/// <param name="Path">The file or folder, as the user gave it.</param>
/// <param name="Files">The files that have parts.</param>
/// <param name="Parts">The parts in them.</param>
/// <param name="Exists">False when it is not there, or cannot be read.</param>
public sealed record ModelLibraryReport(string Path, int Files, int Parts, bool Exists);

/// <summary>
/// The <c>models</c> library: parts made of SPICE model files, which are read where the user keeps them
/// (docs/architecture/03-schematic-model.md, "Imported model files"). Every subcircuit and every diode or transistor model
/// is a part, and so is every module of a Verilog-A file or a compiled one, called <c>file/name</c> (<c>LM358.lib/LM358</c>), with the folders in front for a file in a listed folder. As
/// folders differ between computers, a part is also found by its file's name alone. Thread-safe.
/// </summary>
public sealed class ImportedModels : ILibrarySource
{
    public const string SourceId = "models";

    /// <summary>The heading of parts that others in their file are made of.</summary>
    public const string BuildingBlocks = PartCategories.Imported + "/Building blocks";

    /// <summary>The extensions manufacturers give model files.</summary>
    public static IReadOnlyList<string> Extensions { get; } =
        [".lib", ".mod", ".sub", ".subckt", ".cir", ".ckt", ".mdl", ".model", ".spi", ".spice", ".sp", ".fam", ".inc", ".bjt", ".dio", ".jft", ".mos", ".txt", .. VerilogASource.Extensions, OsdiFile.Extension];

    private static readonly EnumerationOptions Everywhere = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };

    // Weak, as a folder can have a hundred megabytes of models: only those in use stay in memory.
    private readonly ConcurrentDictionary<string, WeakReference<Content>> _files = new(StringComparer.Ordinal);
    private readonly Lazy<Index> _index;
    private volatile bool _stopped;

    /// <param name="paths">The user's model files and folders. Where two have a part of the same name, the first counts.</param>
    public ImportedModels(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Paths = [.. paths];
        _index = new(() => new Index(Paths));
    }

    /// <summary>The files and folders it reads.</summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>What the last scan found, for each of <see cref="Paths"/>; empty until one is done.</summary>
    public IReadOnlyList<ModelLibraryReport> Reports { get; private set; } = [];

    public string Id => SourceId;

    public string DisplayName => "Imported";

    public IReadOnlyList<PartInfo>? ImmediateParts => null;

    /// <summary>Whether a file is one to import, by its name. Text files are left out: they can be anything.</summary>
    public static bool IsModelFile(string path) =>
        Path.GetExtension(path) is var extension && !extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) && Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

    /// <summary>Ends a scan that goes on, when other files are used from now on.</summary>
    public void Stop() => _stopped = true;

    public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        var found = _index.Value.Files.AsParallel().AsOrdered().WithCancellation(cancellationToken)
            .Select(f => (f.Root, Parts: _stopped ? [] : Read(f)?.Parts ?? []))
            .Where(f => f.Parts.Count > 0)
            .ToList();
        if (_stopped)
        {
            yield break;
        }

        var byRoot = found.ToLookup(f => f.Root);
        Reports = [.. Paths.Select((p, i) => new ModelLibraryReport(p, byRoot[i].Count(), byRoot[i].Sum(f => f.Parts.Count), File.Exists(p) || Directory.Exists(p)))];

        // All at once: every batch makes the lists that show the parts sort them again.
        yield return [.. found.SelectMany(f => f.Parts)];
    }

    public ComponentDefinition? LoadDefinition(string name) => Find(name)?.Definition;

    public SymbolDefinition? LoadSymbol(string name) => Find(name)?.Symbol;

    /// <summary>The parts of one of the files, also one in a folder, those to look at first in front; empty for other files.</summary>
    public IReadOnlyList<PartInfo> PartsOf(string path) =>
        _index.Value.ByPath(System.IO.Path.GetFullPath(path)) is { } file && Read(file) is { } content ? InOrder(content) : [];

    /// <summary>Says what a file has to offer. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be read.</summary>
    public static ModelFileCheck Check(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        Content main;
        try
        {
            main = Content.Read(new ModelFile(0, path, Path.GetFileName(path), PartCategories.Imported));
        }
        catch (InvalidDataException e)
        {
            return new ModelFileCheck([], [$"{Path.GetFileName(path)} can't be used: {e.Message}."]);
        }

        var problems = new List<string>();
        if (main.Library is null)
        {
            return new ModelFileCheck(InOrder(main), main.Parts.Count == 0 && main.Problems.Count == 0 ? ["It has no Verilog-A modules."] : main.Problems);
        }

        if (main.Library.IsEncrypted && main.Parts.Count == 0)
        {
            return new ModelFileCheck([], ["It is encrypted, and its header does not say which parts and pins it has. LTspice can still use it with a symbol of its own."]);
        }

        foreach (var reason in main.Library.Subcircuits.Where(s => s.Unsupported is not null).GroupBy(s => s.Unsupported!))
        {
            problems.Add($"{Some([.. reason.Select(s => s.Name)])} left out: {reason.Key}.");
        }

        var absent = main.Missing;
        if (absent.Count > 0)
        {
            problems.Add($"It includes {Names(absent)}, which {(absent.Count == 1 ? "is" : "are")} not next to it. Put {(absent.Count == 1 ? "that file" : "those files")} there.");
        }

        var defined = main.Defined;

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

        return new ModelFileCheck(InOrder(main), problems);

        string Some(IReadOnlyList<string> names) => names.Count == 1 ? $"{names[0]} was" : names.Count <= 3 ? $"{Names(names)} were" : $"{names.Count} parts were";
        static string Names(IReadOnlyList<string> names) => names.Count switch
        {
            1 => names[0],
            <= 3 => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
            _ => $"{names[0]}, {names[1]} and {names.Count - 2} more",
        };
    }

    private static IReadOnlyList<PartInfo> InOrder(Content content) => [.. content.Parts.OrderBy(p => p.Category == BuildingBlocks ? 1 : 0)];

    private ModelPart? Find(string name)
    {
        var slash = name.LastIndexOf('/');
        if (slash <= 0)
        {
            return null;
        }

        var (file, part) = (name[..slash], name[(slash + 1)..]);
        return (_index.Value.ByName(file) is { } listed ? Read(listed)?.Find(part) : null)
            ?? _index.Value.ByFileName(file[(file.LastIndexOf('/') + 1)..]).Select(f => Read(f)?.Find(part)).FirstOrDefault(p => p is not null);
    }

    private Content? Read(ModelFile file)
    {
        if (_files.TryGetValue(file.Path, out var known) && known.TryGetTarget(out var content))
        {
            return content;
        }

        try
        {
            content = Content.Read(file);
            _files[file.Path] = new WeakReference<Content>(content);
            return content;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // One file that cannot be read does not take the others along.
            return null;
        }
    }

    /// <summary>A file to read.</summary>
    /// <param name="Root">Which of <see cref="Paths"/> it is or is in.</param>
    /// <param name="Path">Its full path.</param>
    /// <param name="Name">What its parts' names start with.</param>
    /// <param name="Heading">The heading of its parts in the library.</param>
    private sealed record ModelFile(int Root, string Path, string Name, string Heading);

    /// <summary>All model files, listed once.</summary>
    private sealed class Index
    {
        private readonly Dictionary<string, ModelFile> _byName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ModelFile> _byPath = new(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        private readonly ILookup<string, ModelFile> _byFileName;

        public Index(IReadOnlyList<string> paths)
        {
            for (var i = 0; i < paths.Count; i++)
            {
                foreach (var file in List(i, paths[i]))
                {
                    if (!_byPath.ContainsKey(file.Path) && _byName.TryAdd(file.Name, file))
                    {
                        _byPath.Add(file.Path, file);
                    }
                }
            }

            Files = [.. _byName.Values];
            _byFileName = Files.ToLookup(f => System.IO.Path.GetFileName(f.Path), StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlyList<ModelFile> Files { get; }

        public ModelFile? ByName(string name) => _byName.GetValueOrDefault(name);

        public ModelFile? ByPath(string path) => _byPath.GetValueOrDefault(path);

        public IEnumerable<ModelFile> ByFileName(string name) => _byFileName[name];

        private static IEnumerable<ModelFile> List(int root, string path)
        {
            if (File.Exists(path))
            {
                return [new ModelFile(root, System.IO.Path.GetFullPath(path), System.IO.Path.GetFileName(path), PartCategories.Imported)];
            }

            if (!Directory.Exists(path))
            {
                return [];
            }

            var folder = System.IO.Path.GetFullPath(path);
            return Directory.EnumerateFiles(folder, "*", Everywhere)
                .Where(f => Extensions.Contains(System.IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(f => new ModelFile(root, f, System.IO.Path.GetRelativePath(folder, f).Replace('\\', '/'), $"{PartCategories.Imported}/{System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(f))}"));
        }
    }

    /// <summary>The parts of one file.</summary>
    private sealed class Content
    {
        // Some files have a model for every bin or corner of one part; past this many they get a heading of their own.
        private const int FewParts = 5;

        private readonly Dictionary<string, ModelPart> _parts = new(StringComparer.OrdinalIgnoreCase);

        private Content(ModelLibrary library, ModelFile source, IReadOnlyList<ModelLibrary> included, IReadOnlyList<string> missing)
        {
            Library = library;
            Missing = missing;
            Defined = included.Prepend(library).SelectMany(l => l.Defined).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var extract = new ModelExtract([library, .. included]);
            var file = Path.GetFileName(source.Path);
            var used = library.Subcircuits.SelectMany(s => s.Uses.Where(u => !u.Equals(s.Name, StringComparison.OrdinalIgnoreCase))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var parts = new List<(string Name, ModelPart Part, string? Maker, bool IsBlock)>();
            foreach (var subcircuit in library.Subcircuits.Where(s => s.Unsupported is null))
            {
                var name = NameFor(subcircuit.Name);
                var part = library.IsEncrypted ? ModelPart.Of(subcircuit, name, null, source.Path) : ModelPart.Of(subcircuit, name, () => extract.Subcircuit(subcircuit));
                _parts[name[(source.Name.Length + 1)..]] = part;
                parts.Add((name, part, null, used.Contains(subcircuit.Name)));
            }

            // In a file with subcircuits, the models outside of them are usually what those are made of.
            foreach (var model in library.Models)
            {
                var name = NameFor(model.Name);
                if (ModelPart.Of(model, name, () => extract.Model(model.Name)) is { } part)
                {
                    _parts[name[(source.Name.Length + 1)..]] = part;
                    parts.Add((name, part, model.Manufacturer, library.Subcircuits.Count > 0));
                }
            }

            var heading = source.Heading == PartCategories.Imported && parts.Count(p => !p.IsBlock) > FewParts ? $"{PartCategories.Imported}/{file}" : source.Heading;
            Parts = [.. parts.Select(p => new PartInfo(SourceId, p.Name, string.Join(" · ", new[] { p.Part.Kind, p.Maker, file }.Where(t => !string.IsNullOrEmpty(t))), p.IsBlock ? BuildingBlocks : heading))];

            // The part after the last slash is the title, and names such as LM358/NS have one.
            string NameFor(string name)
            {
                var wanted = name.Replace('/', '-');
                var free = wanted;
                for (var n = 2; _parts.ContainsKey(free); n++)
                {
                    free = $"{wanted} ({n})";
                }

                return $"{source.Name}/{free}";
            }
        }

        /// <summary>The parts of a Verilog-A file, or of a compiled one.</summary>
        private Content(ModelFile source, IReadOnlyList<VerilogAModule> modules, Func<VerilogAModule, VerilogAModel> modelOf, IReadOnlyList<string> problems)
        {
            var file = Path.GetFileName(source.Path);
            var parts = new List<PartInfo>();
            List<string> found = [.. problems];
            foreach (var module in modules)
            {
                if (module.Problem is { } problem)
                {
                    found.Add($"{module.Name} was left out: it {problem}.");
                    continue;
                }

                var name = $"{source.Name}/{module.Name}";
                var part = ModelPart.Of(module, name, modelOf(module));
                _parts[module.Name] = part;
                parts.Add(new PartInfo(SourceId, name, $"{part.Kind} · {file}", source.Heading));
                if (ModelPart.LeftOut(module) is { Count: > 0 } names)
                {
                    found.Add($"Melange can't set {string.Join(", ", names.Take(5))}{(names.Count > 5 ? " and others" : "")} of {module.Name}, which {(names.Count == 1 ? "keeps its" : "keep their")} default.");
                }
            }

            Parts = parts;
            Problems = found;
            Missing = [];
            Defined = ImmutableHashSet<string>.Empty;
        }

        /// <summary>What is in a file of SPICE models; null for one with Verilog-A.</summary>
        public ModelLibrary? Library { get; }

        /// <summary>What is wrong with a file with Verilog-A, in sentences.</summary>
        public IReadOnlyList<string> Problems { get; } = [];

        public IReadOnlyList<PartInfo> Parts { get; }

        /// <summary>The names of the subcircuits in the file and those it includes.</summary>
        public IReadOnlySet<string> Defined { get; }

        /// <summary>The files it includes that are not there.</summary>
        public IReadOnlyList<string> Missing { get; }

        public static Content Read(ModelFile file)
        {
            var extension = Path.GetExtension(file.Path);
            if (extension.Equals(OsdiFile.Extension, StringComparison.OrdinalIgnoreCase))
            {
                return ReadCompiled(file);
            }

            if (VerilogASource.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                return ReadVerilogA(file);
            }

            var library = ModelExtract.ReadLibrary(file.Path);
            var (included, missing) = ModelExtract.IncludedBy(file.Path, library);
            return new Content(library, file, included, missing);
        }

        private static Content ReadVerilogA(ModelFile file)
        {
            var source = ReadSource(file.Path);
            return new Content(
                file,
                source.Modules,
                m => VerilogAModel.FromSource(m.Name, source.Files) with { Reload = () => Again(m.Name) },
                source.Missing.IsEmpty ? [] : [$"It includes {string.Join(", ", source.Missing)}, which {(source.Missing.Length == 1 ? "is" : "are")} not there. It will not compile without."]);

            // As it is when a run needs it: whoever writes a model changes it and runs again.
            VerilogAModel? Again(string module)
            {
                try
                {
                    return VerilogAModel.FromSource(module, ReadSource(file.Path).Files);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                {
                    return null;
                }
            }
        }

        private static VerilogASource ReadSource(string path) => VerilogASource.Read(path, p => File.Exists(p) ? LTspiceText.Decode(File.ReadAllBytes(p)) : null);

        private static Content ReadCompiled(ModelFile file)
        {
            var bytes = File.ReadAllBytes(file.Path);
            var compiled = OsdiFile.Read(bytes);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            return new Content(
                file,
                compiled.IsForThisComputer ? compiled.Modules : [],
                m => VerilogAModel.FromCompiled(m.Name, file.Path, hash),
                !compiled.IsForThisComputer ? [$"It is compiled for {compiled.Platform}, and this computer is {OsdiFile.PlatformName(HostEnvironment.Current.Os, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture)}. Import its source (.va) instead, or a file compiled for this computer."]
                : compiled.Modules.IsEmpty ? ["Melange can't read what is in a compiled model of this system. Import its source (.va) instead."]
                : []);
        }

        public ModelPart? Find(string name) => _parts.GetValueOrDefault(name);
    }
}
