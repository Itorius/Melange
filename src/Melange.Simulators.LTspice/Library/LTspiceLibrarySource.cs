using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Melange.Formats.LTspice;
using Melange.Formats.LTspice.Models;
using Melange.Formats.LTspice.Symbols;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.Symbols;
using Melange.Simulation;

namespace Melange.Simulators.LTspice.Library;

/// <summary>
/// The <c>ltspice</c> library: symbols read in place from <c>lib/sym/**/*.asy</c> of the user's
/// LTspice installation, never copied (docs/architecture/03-schematic-model.md). A part's name is
/// its path under <c>lib/sym</c> without the extension, with <c>/</c> between folders
/// (<c>res</c>, <c>Opamps/LT1001</c>). Like in LTspice, a part is also found when its folder is missing or
/// another one (<c>LT1001</c>); its definition then has the full name. Symbols without a SPICE prefix are not listed. Scans are
/// cached in the per-user state folder, and the items of each symbol that did not map are
/// written to <see cref="LogFileName"/> there. The models of the standard component databases
/// (<c>lib/cmp</c>) are offered by <see cref="Models"/> for the model picker.
/// </summary>
public sealed class LTspiceLibrarySource : ILibrarySource
{
    public const string CacheFileName = "ltspice-symbols.json";
    public const string LogFileName = "ltspice-symbols.log";

    private const int BatchSize = 256;

    private static readonly string[] ModelFiles = ["standard.dio", "standard.bjt", "standard.mos", "standard.jft"];

    private readonly string _symbolFolder;
    private readonly string? _stateFolder;
    private readonly ConcurrentDictionary<string, AsySymbol?> _parsed = new(StringComparer.Ordinal);
    private readonly Lazy<IReadOnlyList<ModelEntry>> _models;
    private readonly Lazy<Dictionary<string, string>> _byFileName;

    /// <param name="libraryFolder">LTspice's <c>lib</c> folder.</param>
    /// <param name="stateFolder">Where to keep the scan cache and log; null to keep neither.</param>
    public LTspiceLibrarySource(string libraryFolder, string? stateFolder = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryFolder);
        LibraryFolder = Path.GetFullPath(libraryFolder);
        _symbolFolder = Path.Combine(LibraryFolder, "sym");
        _stateFolder = stateFolder;
        _models = new(LoadModels);
        _byFileName = new(LoadFileNames);
    }

    public string LibraryFolder { get; }

    public string Id => LTspiceSymbolMapper.SourceId;

    public string DisplayName => "LTspice";

    public IReadOnlyList<PartInfo>? ImmediateParts => null;

    /// <summary>
    /// The source for an installation, using <paramref name="libraryFolder"/> (a setting) when
    /// given, else the folder detection found; null when there is neither.
    /// </summary>
    public static LTspiceLibrarySource? For(SimulatorInstallation? installation, string? libraryFolder, string? stateFolder)
    {
        var folder = string.IsNullOrWhiteSpace(libraryFolder) ? installation?.LibraryFolder : libraryFolder;
        return string.IsNullOrWhiteSpace(folder) ? null : new LTspiceLibrarySource(folder, stateFolder);
    }

    /// <summary>The <c>.model</c>s of LTspice's standard component databases.</summary>
    public IReadOnlyList<ModelEntry> Models => _models.Value;

    /// <summary>The standard models for a device type (<c>D</c>, <c>NPN</c>, <c>PNP</c>, <c>NMOS</c>, <c>PMOS</c>, <c>NJF</c>, <c>PJF</c>), by name.</summary>
    public IReadOnlyList<ModelEntry> ModelsOf(string deviceType)
    {
        ArgumentNullException.ThrowIfNull(deviceType);
        return [.. Models.Where(m => string.Equals(m.DeviceType, deviceType, StringComparison.OrdinalIgnoreCase)).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_symbolFolder))
        {
            yield break;
        }

        var cache = _stateFolder is null ? null : LibraryScanCache.Load(Path.Combine(_stateFolder, CacheFileName), Id);
        var log = new StringBuilder();
        var batch = new List<PartInfo>(BatchSize);
        foreach (var file in SymbolFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cache is null || !cache.TryGet(file, out var parts))
            {
                parts = await ParseAsync(file, log, cancellationToken).ConfigureAwait(false);
                cache?.Set(file, parts);
            }

            batch.AddRange(parts);
            if (batch.Count >= BatchSize)
            {
                yield return batch;
                batch = new List<PartInfo>(BatchSize);
            }
        }

        if (batch.Count > 0)
        {
            yield return batch;
        }

        cache?.Save();
        WriteLog(log);
    }

    public ComponentDefinition? LoadDefinition(string name) =>
        Find(name) is var (found, asy) ? LTspiceSymbolMapper.MapDefinition(asy, found, []) : null;

    public SymbolDefinition? LoadSymbol(string name) =>
        Find(name) is var (found, asy) ? LTspiceSymbolMapper.MapSymbol(asy, found, []) : null;

    private async Task<IReadOnlyList<PartInfo>> ParseAsync(FileInfo file, StringBuilder log, CancellationToken cancellationToken)
    {
        var name = NameOf(file);
        AsySymbol asy;
        try
        {
            asy = AsyReader.Read(await File.ReadAllBytesAsync(file.FullName, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Append(name).Append(": could not be read: ").Append(e.Message).Append('\n');
            return [];
        }

        var items = new List<string>();
        LTspiceSymbolMapper.MapSymbol(asy, name, items);
        var definition = LTspiceSymbolMapper.MapDefinition(asy, name, items);
        foreach (var item in items)
        {
            log.Append(name).Append(": ").Append(item).Append('\n');
        }

        if (definition is null)
        {
            return [];
        }

        var slash = name.LastIndexOf('/');
        return [new PartInfo(Id, name, definition.Description, slash < 0 ? PartCategories.Of(definition) : name[..slash])];
    }

    /// <summary>The symbol of a part name, or else the one with that file name in another folder, and its full name.</summary>
    private (string Name, AsySymbol Symbol)? Find(string name)
    {
        if (Parse(name) is { } asy)
        {
            return (name, asy);
        }

        return _byFileName.Value.TryGetValue(name[(name.LastIndexOf('/') + 1)..], out var other) && Parse(other) is { } moved ? (other, moved) : null;
    }

    private Dictionary<string, string> LoadFileNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in SymbolFiles())
        {
            names.TryAdd(Path.GetFileNameWithoutExtension(file.Name), NameOf(file));
        }

        return names;
    }

    private IEnumerable<FileInfo> SymbolFiles() => !Directory.Exists(_symbolFolder) ? [] : new DirectoryInfo(_symbolFolder)
        .EnumerateFiles("*.asy", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true })
        .OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase);

    private AsySymbol? Parse(string name) =>
        _parsed.GetOrAdd(name, n =>
        {
            var path = PathOf(n);
            if (path is null || !File.Exists(path))
            {
                return null;
            }

            try
            {
                return AsyReader.Read(File.ReadAllBytes(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        });

    /// <summary>The file of a part name, or null when the name would leave the symbol folder.</summary>
    private string? PathOf(string name)
    {
        if (name.Length == 0 || name.Split('/').Any(part => part is "" or "." or ".."))
        {
            return null;
        }

        var path = Path.GetFullPath(Path.Combine(_symbolFolder, name.Replace('/', Path.DirectorySeparatorChar) + ".asy"));
        return path.StartsWith(_symbolFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private string NameOf(FileInfo file) =>
        Path.ChangeExtension(Path.GetRelativePath(_symbolFolder, file.FullName), null)!.Replace(Path.DirectorySeparatorChar, '/');

    private void WriteLog(StringBuilder log)
    {
        if (_stateFolder is null || log.Length == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_stateFolder);
            File.WriteAllText(Path.Combine(_stateFolder, LogFileName), log.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The log is for curiosity only.
        }
    }

    private List<ModelEntry> LoadModels()
    {
        var models = new List<ModelEntry>();
        var folder = Path.Combine(LibraryFolder, "cmp");
        foreach (var file in ModelFiles.Select(f => Path.Combine(folder, f)).Where(File.Exists))
        {
            try
            {
                models.AddRange(ModelFileReader.Read(LTspiceText.Decode(File.ReadAllBytes(file)), file));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A missing database only means fewer models to pick from.
            }
        }

        return models;
    }
}
