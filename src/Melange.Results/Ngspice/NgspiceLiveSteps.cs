using System.Collections.Concurrent;

namespace Melange.Results.Ngspice;

/// <summary>
/// Follows the steps of a run, which each have a raw file and of which several are simulated at the same time, as one stepped plot.
/// So points are also added before others: only those up to the first step that goes on are settled
/// (<see cref="Results.Plot.SettledCount"/>).
/// </summary>
/// <param name="path">The file of a step, counted from 0.</param>
/// <param name="parameters">The parameter values of a step.</param>
/// <param name="sweep">What a DC sweep sweeps.</param>
/// <param name="savedFrom">The time from which a transient is saved.</param>
/// <param name="maxBytes">Stop following after this much data of all steps together.</param>
/// <remarks><see cref="Start"/> and <see cref="End"/> may be called on any thread, the rest on one.</remarks>
public sealed class NgspiceLiveSteps(Func<int, string> path, Func<int, IReadOnlyDictionary<string, double>> parameters, string? sweep = null, double savedFrom = 0, long maxBytes = NgspiceLiveReader.DefaultMaxBytes) : ILiveResults
{
    private readonly ConcurrentDictionary<int, bool> _ended = new();
    private readonly SortedDictionary<int, NgspiceLiveReader> _steps = [];
    private readonly HashSet<int> _complete = [];
    private readonly List<IReadOnlyDictionary<string, double>> _parameters = [];

    /// <inheritdoc/>
    public Plot? Plot { get; private set; }

    /// <summary>The steps cannot be followed, or not as one plot.</summary>
    public bool IsUnsupported { get; private set; }

    /// <inheritdoc/>
    public bool IsFull { get; private set; }

    /// <summary>What was read of the steps that go on.</summary>
    public IEnumerable<(int Step, Plot Plot)> Unfinished => _steps.Where(s => !_complete.Contains(s.Key) && s.Value.Plot is not null).Select(s => (s.Key, s.Value.Plot!));

    /// <summary>A step begins.</summary>
    public void Start(int step) => _ended.TryAdd(step, false);

    /// <summary>A step ended: its file has all it is going to have.</summary>
    public void End(int step) => _ended[step] = true;

    /// <inheritdoc/>
    public bool Poll(CancellationToken cancellationToken = default)
    {
        if (IsUnsupported || IsFull)
        {
            return false;
        }

        var isNew = false;
        foreach (var (step, hasEnded) in _ended.OrderBy(s => s.Key))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (_complete.Contains(step))
            {
                continue;
            }

            if (!_steps.TryGetValue(step, out var reader))
            {
                _steps[step] = reader = new NgspiceLiveReader(path(step), sweep, savedFrom, maxBytes);
            }

            isNew |= reader.Poll(cancellationToken);
            IsUnsupported |= reader.IsUnsupported;
            if (hasEnded && (reader.IsUpToDate || reader.Plot is null))
            {
                _complete.Add(step);
            }
        }

        IsFull = _steps.Values.Any(s => s.IsFull) || _steps.Values.Sum(s => s.Size) >= maxBytes;
        if (IsUnsupported || !isNew)
        {
            return false;
        }

        List<(Plot Plot, int Step)> parts = [.. _steps.Where(s => s.Value.Plot is not null).Select(s => (s.Value.Plot!, s.Key))];
        while (_parameters.Count <= parts[^1].Step)
        {
            _parameters.Add(parameters(_parameters.Count));
        }

        var settled = 0;
        for (var step = 0; step <= parts[^1].Step; step++)
        {
            settled += _steps.GetValueOrDefault(step)?.Plot?.PointCount ?? 0;
            if (!_complete.Contains(step))
            {
                break;
            }
        }

        try
        {
            Plot = NgspiceRawReader.JoinSteps(path(parts[0].Step), parts, _parameters, settled);
        }
        catch (RawFormatException)
        {
            IsUnsupported = true;
            return false;
        }

        return true;
    }
}
