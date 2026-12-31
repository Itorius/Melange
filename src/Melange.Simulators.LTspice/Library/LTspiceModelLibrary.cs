using System.Collections.Concurrent;
using Melange.Formats.LTspice;
using Melange.Formats.LTspice.Models;
using Melange.Netlist;

namespace Melange.Simulators.LTspice.Library;

/// <summary>
/// The models of an installed LTspice, read in place: the standard ones in <c>lib/cmp</c>, and the files in <c>lib/sub</c> that
/// symbols name. Many of the latter are encrypted; those are found, but stay unread.
/// </summary>
/// <param name="libraryFolder">LTspice's <c>lib</c> folder.</param>
public sealed class LTspiceModelLibrary(string libraryFolder) : IModelLibrary
{
    private static readonly Dictionary<string, (string File, string[] Types)> StandardFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["D"] = ("standard.dio", ["D"]),
        ["Q"] = ("standard.bjt", ["NPN", "PNP"]),
        ["M"] = ("standard.mos", ["NMOS", "PMOS"]),
        ["J"] = ("standard.jft", ["NJF", "PJF"]),
    };

    private readonly string _folder = Path.GetFullPath(libraryFolder);
    private readonly ConcurrentDictionary<string, Lazy<ModelFile?>> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<Dictionary<string, string>> _byFileName = new(() => FileNames(Path.Combine(Path.GetFullPath(libraryFolder), "sub")));

    public string Simulator => "LTspice";

    public LibraryModel? Standard(string spicePrefix, string name)
    {
        ArgumentNullException.ThrowIfNull(spicePrefix);
        ArgumentNullException.ThrowIfNull(name);
        return StandardFiles.TryGetValue(spicePrefix, out var standard)
            ? Read(Path.Combine(_folder, "cmp", standard.File))?.Model(name, standard.Types)
            : null;
    }

    public bool HasFile(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return PathOf(file) is not null;
    }

    public LibraryModel? Find(string file, string name, bool isSubcircuit)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(name);
        return PathOf(file) is { } path && Read(path) is { } models ? isSubcircuit ? models.Subcircuit(name) : models.Model(name, null) : null;
    }

    private ModelFile? Read(string path) => _files.GetOrAdd(path, p => new Lazy<ModelFile?>(() =>
    {
        try
        {
            return File.Exists(p) ? new ModelFile(p) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    })).Value;

    /// <summary>The file LTspice loads for a name: relative to its library's folders, or else the one of that name in another folder of <c>sub</c>. Never one outside the library.</summary>
    private string? PathOf(string file)
    {
        var relative = file.Trim().Trim('"').Replace('\\', '/');
        if (relative.Length == 0 || relative.StartsWith('/') || Path.IsPathRooted(relative) || relative.Contains(':', StringComparison.Ordinal) || relative.Split('/').Contains(".."))
        {
            return null;
        }

        return new[] { "sub", "cmp" }.Select(f => Path.Combine(_folder, f, relative.Replace('/', Path.DirectorySeparatorChar))).FirstOrDefault(File.Exists)
            ?? _byFileName.Value.GetValueOrDefault(relative[(relative.LastIndexOf('/') + 1)..]);
    }

    private static Dictionary<string, string> FileNames(string folder)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(folder))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var path in Directory.EnumerateFiles(folder, "*", options).OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                names.TryAdd(Path.GetFileName(path), path);
            }
        }

        return names;
    }

    private sealed class ModelFile
    {
        private readonly ModelLibrary _library;
        private readonly ModelExtract _extract;
        private readonly bool _isUnreadable;
        private readonly ConcurrentDictionary<(string Name, bool IsSubcircuit), LibraryModel> _found = new();

        public ModelFile(string path)
        {
            var text = LTspiceText.Decode(File.ReadAllBytes(path));
            _library = ModelLibraryReader.Read(text, path);

            // LTspice has a second way of encrypting, without a header that says so.
            _isUnreadable = _library.IsEncrypted || (_library.Subcircuits.Count == 0 && _library.Models.Count == 0 && text.Take(4000).Count(c => char.IsControl(c) && !char.IsWhiteSpace(c)) > 10);
            _extract = new ModelExtract([_library, .. ModelExtract.IncludedBy(path, _library).Included]);
        }

        public LibraryModel? Subcircuit(string name) =>
            _isUnreadable ? Encrypted(name, true)
            : _library.Subcircuits.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } subcircuit ? _found.GetOrAdd((Key(name), true), _ => new LibraryModel(_extract.Subcircuit(subcircuit)))
            : null;

        /// <param name="name">The model.</param>
        /// <param name="types">The device types it can have; null for any.</param>
        public LibraryModel? Model(string name, string[]? types) =>
            _isUnreadable ? Encrypted(name, false)
            : _library.Models.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } model && types?.Contains(model.DeviceType, StringComparer.OrdinalIgnoreCase) != false ? _found.GetOrAdd((Key(name), false), _ => new LibraryModel(_extract.Model(model.Name)))
            : null;

        private LibraryModel Encrypted(string name, bool isSubcircuit) => _found.GetOrAdd((Key(name), isSubcircuit), _ => new LibraryModel((string?)null));

        private static string Key(string name) => name.ToUpperInvariant();
    }
}
