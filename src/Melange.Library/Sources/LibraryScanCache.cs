using System.Text.Json;
using System.Text.Json.Nodes;

namespace Melange.Library.Sources;

/// <summary>
/// Remembers which parts each library file holds, keyed by the file's path, size and last write
/// time, so a source that reads files (LTspice's symbol folder) only parses what changed since
/// the last start. Kept as one JSON file per source in the per-user state folder; a missing,
/// unreadable or outdated cache is simply empty. Not thread-safe; one scan uses one cache.
/// </summary>
public sealed class LibraryScanCache
{
    public const string Format = "melange.library-cache";
    // 2: LTspice symbols with two-letter prefixes (QN, MP, ...) became parts; older caches list them as none.
    // 3: LTspice symbols outside any folder got a category.
    public const int Version = 3;

    private readonly string _path;
    private readonly string _sourceId;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    private LibraryScanCache(string path, string sourceId)
    {
        _path = path;
        _sourceId = sourceId;
    }

    /// <summary>How many files were answered from the cache since it was loaded.</summary>
    public int Hits { get; private set; }

    /// <summary>Loads the cache of <paramref name="sourceId"/> from <paramref name="path"/>, or starts an empty one.</summary>
    public static LibraryScanCache Load(string path, string sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        var cache = new LibraryScanCache(path, sourceId);
        try
        {
            if (File.Exists(path))
            {
                cache.Parse(File.ReadAllText(path));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            // A cache is only an optimisation: start over.
            cache._entries.Clear();
        }

        return cache;
    }

    /// <summary>The parts of <paramref name="file"/> when it has not changed since they were cached.</summary>
    public bool TryGet(FileInfo file, out IReadOnlyList<PartInfo> parts)
    {
        ArgumentNullException.ThrowIfNull(file);
        _seen.Add(file.FullName);
        if (_entries.TryGetValue(file.FullName, out var entry) && entry.Length == file.Length && entry.Modified == file.LastWriteTimeUtc.Ticks)
        {
            Hits++;
            parts = entry.Parts;
            return true;
        }

        parts = [];
        return false;
    }

    /// <summary>Records the parts read from <paramref name="file"/>.</summary>
    public void Set(FileInfo file, IReadOnlyList<PartInfo> parts)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(parts);
        _seen.Add(file.FullName);
        _entries[file.FullName] = new Entry(file.Length, file.LastWriteTimeUtc.Ticks, [.. parts]);
    }

    /// <summary>
    /// Writes the cache, keeping only files looked up or set since it was loaded, so deleted
    /// files drop out. Failure to write is ignored; the next start scans again.
    /// </summary>
    public void Save()
    {
        var files = new JsonArray();
        foreach (var (path, entry) in _entries.Where(e => _seen.Contains(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            var parts = new JsonArray();
            foreach (var part in entry.Parts)
            {
                parts.Add(new JsonObject { ["name"] = part.Name, ["description"] = part.Description, ["category"] = part.Category });
            }

            files.Add(new JsonObject { ["path"] = path, ["length"] = entry.Length, ["modified"] = entry.Modified, ["parts"] = parts });
        }

        var root = new JsonObject { ["format"] = Format, ["version"] = Version, ["source"] = _sourceId, ["files"] = files };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString());
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not worth bothering the user about.
        }
    }

    private void Parse(string text)
    {
        if (JsonNode.Parse(text) is not JsonObject root ||
            root["format"]?.GetValue<string>() != Format ||
            root["version"]?.GetValue<int>() != Version ||
            root["source"]?.GetValue<string>() != _sourceId ||
            root["files"] is not JsonArray files)
        {
            return;
        }

        foreach (var file in files.OfType<JsonObject>())
        {
            var parts = (file["parts"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Select(p => new PartInfo(_sourceId, p["name"]!.GetValue<string>(), p["description"]?.GetValue<string>() ?? "", p["category"]?.GetValue<string>() ?? ""))
                .ToList();
            _entries[file["path"]!.GetValue<string>()] = new Entry(file["length"]!.GetValue<long>(), file["modified"]!.GetValue<long>(), parts);
        }
    }

    private sealed record Entry(long Length, long Modified, IReadOnlyList<PartInfo> Parts);
}
