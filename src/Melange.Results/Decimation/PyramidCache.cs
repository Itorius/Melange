using System.Collections.Concurrent;

namespace Melange.Results.Decimation;

/// <summary>
/// Builds each trace's <see cref="MinMaxPyramid"/> once, in the background, and keeps it while the
/// dataset is open. Thread-safe.
/// </summary>
public sealed class PyramidCache
{
    private readonly ConcurrentDictionary<(ResultVector Vector, TraceQuantity Quantity), Lazy<Task<MinMaxPyramid>>> _pyramids = new();

    // Earlier pyramids of the vectors, to continue from, and how many of their points are still the same.
    private readonly ConcurrentDictionary<(ResultVector Vector, TraceQuantity Quantity), (MinMaxPyramid Pyramid, int Same)> _earlier = new();

    /// <summary>
    /// The plot has grown: vectors were replaced by ones that start with the same values. Their pyramids are continued
    /// when they are asked for; those of vectors not in <paramref name="longer"/> are dropped. Not while pyramids are being built.
    /// </summary>
    /// <param name="longer">The vectors and what takes their place.</param>
    /// <param name="same">How many of the first points are the same in both.</param>
    public void Grow(IReadOnlyDictionary<ResultVector, ResultVector> longer, int same)
    {
        ArgumentNullException.ThrowIfNull(longer);
        var kept = _earlier.Select(p => KeyValuePair.Create(p.Key, (p.Value.Pyramid, Math.Min(p.Value.Same, same)))).ToList();
        kept.AddRange(_pyramids.Where(p => p.Value.IsValueCreated && p.Value.Value.IsCompletedSuccessfully).Select(p => KeyValuePair.Create(p.Key, (p.Value.Value.Result, same))));
        _pyramids.Clear();
        _earlier.Clear();
        foreach (var ((vector, quantity), pyramid) in kept)
        {
            if (longer.TryGetValue(vector, out var next))
            {
                _earlier[(next, quantity)] = pyramid;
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
            var (earlier, same) = _earlier.GetValueOrDefault(key);
            return await Task.Run(() => MinMaxPyramid.Build(source, earlier, same)).ConfigureAwait(false);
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
        _earlier.Clear();
    }
}
