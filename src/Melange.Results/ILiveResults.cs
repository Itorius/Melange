namespace Melange.Results;

/// <summary>Results that are read while the simulator still writes them (docs/architecture/06-results.md, "Live data").</summary>
/// <remarks>Not thread-safe, but the plots it gave stay as they are and can be read while it goes on.</remarks>
public interface ILiveResults
{
    /// <summary>After how much of the result file following stops when nothing else is asked: 512 MB, 10 to 20 million points of 6 vectors.</summary>
    const long DefaultMaxBytes = 512L << 20;

    /// <summary>What was read so far; null before the first two points.</summary>
    Plot? Plot { get; }

    /// <summary>These results cannot be followed.</summary>
    bool IsUnsupported { get; }

    /// <summary>The limit was reached; nothing more is read.</summary>
    bool IsFull { get; }

    /// <summary>Reads what was added since the last call.</summary>
    /// <returns>Whether there are new or other points, in a new <see cref="Plot"/>.</returns>
    bool Poll(CancellationToken cancellationToken = default);
}
