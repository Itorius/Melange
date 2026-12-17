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
            return await Task.Run(() => MinMaxPyramid.Build(source)).ConfigureAwait(false);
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

    public void Clear() => _pyramids.Clear();
}
