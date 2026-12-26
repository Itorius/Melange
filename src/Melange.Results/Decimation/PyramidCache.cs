using System.Collections.Concurrent;

namespace Melange.Results.Decimation;

/// <summary>
/// Builds each trace's <see cref="MinMaxPyramid"/> once, in the background, and keeps it while the
/// dataset is open. Thread-safe.
/// </summary>
public sealed class PyramidCache
{
    private readonly ConcurrentDictionary<(ResultVector Vector, TraceQuantity Quantity), Lazy<Task<MinMaxPyramid>>> _pyramids = new();

    // Pyramids of the vectors when they were shorter, to continue from.
    private readonly ConcurrentDictionary<(ResultVector Vector, TraceQuantity Quantity), MinMaxPyramid> _shorter = new();

    /// <summary>
    /// The plot has grown: vectors were replaced by longer ones that start with the same values. Their pyramids are continued
    /// when they are asked for; those of vectors not in <paramref name="longer"/> are dropped. Not while pyramids are being built.
    /// </summary>
    public void Grow(IReadOnlyDictionary<ResultVector, ResultVector> longer)
    {
        ArgumentNullException.ThrowIfNull(longer);
        var kept = _shorter.ToList();
        kept.AddRange(_pyramids.Where(p => p.Value.IsValueCreated && p.Value.Value.IsCompletedSuccessfully).Select(p => KeyValuePair.Create(p.Key, p.Value.Value.Result)));
        _pyramids.Clear();
        _shorter.Clear();
        foreach (var ((vector, quantity), pyramid) in kept)
        {
            if (longer.TryGetValue(vector, out var next))
            {
                _shorter[(next, quantity)] = pyramid;
            }
        }
    }

    /// <summary>The pyramid for <paramref name="source"/>, building it on the thread pool the first time.</summary>
    public Task<MinMaxPyramid> GetAsync(TraceSamples source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var key = (source.Vector, source.Quantity);
        while (true)
        {
            var lazy = _pyramids.GetOrAdd(key, _ => new Lazy<Task<MinMaxPyramid>>(() => Build(key, source)));
            if (!lazy.Value.IsFaulted)
            {
                return lazy.Value;
            }

            // A build that failed before (the file was unreadable then): try again.
            _pyramids.TryRemove(new KeyValuePair<(ResultVector, TraceQuantity), Lazy<Task<MinMaxPyramid>>>(key, lazy));
        }
    }

    private async Task<MinMaxPyramid> Build((ResultVector, TraceQuantity) key, TraceSamples source)
    {
        try
        {
            return await Task.Run(() => MinMaxPyramid.Build(source, _shorter.GetValueOrDefault(key))).ConfigureAwait(false);
        }
        catch
        {
            // Not kept, so the next request builds it again.
            _pyramids.TryRemove(key, out _);
            throw;
        }
    }

    /// <summary>The pyramid if it is built already, else null.</summary>
    public MinMaxPyramid? TryGet(ResultVector vector, TraceQuantity quantity) =>
        _pyramids.TryGetValue((vector, quantity), out var lazy) && lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully
            ? lazy.Value.Result
            : null;

    public void Clear()
    {
        _pyramids.Clear();
        _shorter.Clear();
    }
}
