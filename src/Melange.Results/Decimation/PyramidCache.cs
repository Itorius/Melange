using System.Collections.Concurrent;

namespace Melange.Results.Decimation;

/// <summary>
/// Builds each trace's <see cref="MinMaxPyramid"/> once, in the background, and keeps it while the
/// dataset is open. Thread-safe.
/// </summary>
public sealed class PyramidCache
{
    private readonly ConcurrentDictionary<(ResultVector Vector, TraceQuantity Quantity), Lazy<Task<MinMaxPyramid>>> _pyramids = new();

    /// <summary>The pyramid for <paramref name="source"/>, building it on the thread pool the first time.</summary>
    public Task<MinMaxPyramid> GetAsync(TraceSamples source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var lazy = _pyramids.GetOrAdd((source.Vector, source.Quantity), _ => new Lazy<Task<MinMaxPyramid>>(() => Task.Run(() => MinMaxPyramid.Build(source))));
        var task = lazy.Value;
        if (task.IsFaulted)
        {
            // Let a later call try again (the file may have been readable by then).
            _pyramids.TryRemove(new KeyValuePair<(ResultVector, TraceQuantity), Lazy<Task<MinMaxPyramid>>>((source.Vector, source.Quantity), lazy));
        }

        return task;
    }

    /// <summary>The pyramid if it is built already, else null.</summary>
    public MinMaxPyramid? TryGet(ResultVector vector, TraceQuantity quantity) =>
        _pyramids.TryGetValue((vector, quantity), out var lazy) && lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully
            ? lazy.Value.Result
            : null;

    public void Clear() => _pyramids.Clear();
}
