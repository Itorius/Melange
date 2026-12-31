using System.Collections.Concurrent;
using Melange.Core.Diagnostics;
using Melange.Library.Symbols;

namespace Melange.Library.Sources;

/// <summary>Parts that a source added to a <see cref="LibraryCatalog"/>.</summary>
public sealed class PartsAddedEventArgs(ILibrarySource source, IReadOnlyList<PartInfo> parts) : EventArgs
{
    public ILibrarySource Source { get; } = source;

    public IReadOnlyList<PartInfo> Parts { get; } = parts;
}

/// <summary>
/// One list of parts merged from every library source, each tagged with its source. Parts of
/// sources that list them at once are available as soon as the source is added; the rest stream
/// in from <see cref="ScanAsync"/>, which never blocks the caller's thread. Definitions and
/// symbols are loaded on first use, also for parts not listed yet, so a project can open before
/// scanning finishes. Thread-safe; <see cref="PartsAdded"/> is raised on a background thread.
/// </summary>
public sealed class LibraryCatalog : ISymbolCatalog
{
    private readonly Lock _lock = new();
    private readonly List<ILibrarySource> _sources = [];
    private readonly HashSet<ILibrarySource> _scanned = [];
    private readonly List<Task> _scans = [];
    private readonly List<PartInfo> _parts = [];
    private readonly HashSet<string> _references = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly ConcurrentDictionary<string, ComponentDefinition?> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SymbolDefinition?> _symbols = new(StringComparer.OrdinalIgnoreCase);

    public const string ScanFailedCode = "library.scan-failed";

    /// <summary>Raised when parts were added, on a background thread; or, without parts, when <see cref="Replace"/> took some away.</summary>
    public event EventHandler<PartsAddedEventArgs>? PartsAdded;

    /// <summary>A catalog of the built-in <c>melange-basic</c> parts only.</summary>
    public static LibraryCatalog CreateBasic()
    {
        var catalog = new LibraryCatalog();
        catalog.Add(BasicLibrarySource.Instance);
        return catalog;
    }

    public IReadOnlyList<ILibrarySource> Sources
    {
        get
        {
            lock (_lock)
            {
                return [.. _sources];
            }
        }
    }

    /// <summary>Every part listed so far, in the order the sources were added and then as listed.</summary>
    public IReadOnlyList<PartInfo> Parts
    {
        get
        {
            lock (_lock)
            {
                return [.. _parts];
            }
        }
    }

    /// <summary>Problems found while scanning, such as a source that failed.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics
    {
        get
        {
            lock (_lock)
            {
                return [.. _diagnostics];
            }
        }
    }

    /// <summary>Adds a source; its immediate parts are listed at once.</summary>
    public void Add(ILibrarySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Id, nameof(source));
        lock (_lock)
        {
            if (_sources.Any(s => string.Equals(s.Id, source.Id, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"The catalog already has a source '{source.Id}'.", nameof(source));
            }

            _sources.Add(source);
        }

        // Earlier lookups for this source found nothing; let them be tried again.
        ForgetSource(source.Id);
        if (source.ImmediateParts is { Count: > 0 } parts)
        {
            Append(source, parts);
        }
    }

    /// <summary>Adds a source in place of the one with the same id, whose parts are taken off the list; just adds it when there is none.</summary>
    public void Replace(ILibrarySource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        List<PartInfo> removed;
        lock (_lock)
        {
            foreach (var old in _sources.Where(s => string.Equals(s.Id, source.Id, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _sources.Remove(old);
                _scanned.Remove(old);
            }

            removed = [.. _parts.Where(p => string.Equals(p.Source, source.Id, StringComparison.OrdinalIgnoreCase))];
            foreach (var part in removed)
            {
                _parts.Remove(part);
                _references.Remove(part.Reference);
            }
        }

        Add(source);
        if (removed.Count > 0)
        {
            PartsAdded?.Invoke(this, new PartsAddedEventArgs(source, []));
        }
    }

    /// <summary>
    /// Lists the parts of every source not scanned yet, all sources in parallel on the thread
    /// pool. A source that fails adds a diagnostic and does not stop the others.
    /// </summary>
    public Task ScanAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            List<ILibrarySource> pending = [.. _sources.Where(_scanned.Add)];
            var scan = Task.WhenAll(pending.Select(source => Task.Run(() => ScanSourceAsync(source, cancellationToken), cancellationToken)));
            _scans.RemoveAll(s => s.IsCompleted);
            _scans.Add(scan);
            return scan;
        }
    }

    /// <summary>Completes when the scans going on have ended, whoever started them and however they end.</summary>
    public Task WhenScannedAsync()
    {
        lock (_lock)
        {
            return Task.WhenAll(_scans.Select(s => s.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default)));
        }
    }

    public ComponentDefinition? Find(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return _definitions.GetOrAdd(reference, r => Split(r) is var (source, name) ? source.LoadDefinition(name) : null);
    }

    public SymbolDefinition? FindSymbol(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return _symbols.GetOrAdd(reference, r => Split(r) is var (source, name) ? source.LoadSymbol(name) : null);
    }

    /// <summary>
    /// Parts whose name, description or category contains every word of <paramref name="query"/>,
    /// ignoring case. Names that start with the first word come first, then shorter names, both without folders.
    /// An empty query gives every part.
    /// </summary>
    /// <param name="query">The words to look for.</param>
    /// <param name="own">Parts of a project, which come first and take the place of those with the same reference.</param>
    public IReadOnlyList<PartInfo> Search(string query, IReadOnlyCollection<PartInfo>? own = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var parts = Parts;
        if (own is { Count: > 0 })
        {
            var references = own.Select(p => p.Reference).ToHashSet(StringComparer.OrdinalIgnoreCase);
            parts = [.. own, .. parts.Where(p => !references.Contains(p.Reference))];
        }

        if (words.Length == 0)
        {
            return parts;
        }

        return
        [
            .. parts
                .Where(p => words.All(w => Matches(p, w)))
                .OrderBy(p => p.ShortName.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(p => p.ShortName.Length)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static bool Matches(PartInfo part, string word) =>
        part.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        part.Description.Contains(word, StringComparison.OrdinalIgnoreCase) ||
        part.Category.Contains(word, StringComparison.OrdinalIgnoreCase);

    private async Task ScanSourceAsync(ILibrarySource source, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var batch in source.ScanAsync(cancellationToken).ConfigureAwait(false))
            {
                Append(source, batch);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_lock)
            {
                // Scanning can be started again later.
                _scanned.Remove(source);
            }

            throw;
        }
#pragma warning disable CA1031 // A broken library must not take the editor down; it is reported instead.
        catch (Exception e)
#pragma warning restore CA1031
        {
            lock (_lock)
            {
                _diagnostics.Add(Diagnostic.Error(ScanFailedCode, $"Library '{source.DisplayName}' could not be read: {e.Message}"));
            }
        }
    }

    private void Append(ILibrarySource source, IReadOnlyList<PartInfo> batch)
    {
        var added = new List<PartInfo>(batch.Count);
        lock (_lock)
        {
            if (!_sources.Contains(source))
            {
                // Replaced while it was being scanned.
                return;
            }

            foreach (var part in batch)
            {
                if (!string.Equals(part.Source, source.Id, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Source '{source.Id}' listed {part.Reference}, which belongs to another source.");
                }

                if (_references.Add(part.Reference))
                {
                    _parts.Add(part);
                    added.Add(part);
                }
            }
        }

        if (added.Count > 0)
        {
            PartsAdded?.Invoke(this, new PartsAddedEventArgs(source, added));
        }
    }

    private (ILibrarySource Source, string Name)? Split(string reference)
    {
        var colon = reference.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == reference.Length - 1)
        {
            return null;
        }

        var id = reference[..colon];
        lock (_lock)
        {
            var source = _sources.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            return source is null ? null : (source, reference[(colon + 1)..]);
        }
    }

    private void ForgetSource(string id)
    {
        var prefix = id + ":";
        foreach (var key in _definitions.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            _definitions.TryRemove(key, out _);
        }

        foreach (var key in _symbols.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            _symbols.TryRemove(key, out _);
        }
    }
}
