namespace Melange.Results.Digital;

/// <summary>
/// A digital signal in one run: its state at the start, and the times at which it changed. It has no samples in between, and its
/// times are not those of other signals.
/// </summary>
public sealed class LogicWave
{
    private readonly double[] _times;
    private readonly LogicState[] _states;

    private LogicWave(double[] times, LogicState[] states)
    {
        _times = times;
        _states = states;
    }

    /// <summary>A run without results.</summary>
    public static LogicWave Empty { get; } = new([], []);

    /// <summary>The state at the start and the changes after it.</summary>
    public int Count => _times.Length;

    /// <summary>Where each state begins, rising; the first one is the start of the run.</summary>
    public ReadOnlySpan<double> Times => _times;

    public ReadOnlySpan<LogicState> States => _states;

    /// <summary>The last state that began at <paramref name="x"/> or before, and the first one before the run; -1 when there is none.</summary>
    public int IndexAt(double x)
    {
        if (Count == 0)
        {
            return -1;
        }

        var at = Array.BinarySearch(_times, x);
        return at >= 0 ? at : Math.Max(~at - 1, 0);
    }

    /// <summary>The state at a time; null when the run has no results.</summary>
    public LogicState? At(double x) => IndexAt(x) is >= 0 and var at ? _states[at] : null;

    /// <summary>Puts a wave together from states in the order of their times.</summary>
    public sealed class Builder
    {
        private readonly List<double> _times = [];
        private readonly List<LogicState> _states = [];

        /// <summary>
        /// The state from a time on. What is no change is left out, and of several at the same time the last one counts. Times do not go back.
        /// </summary>
        public void Add(double time, LogicState state)
        {
            if (_times.Count > 0 && time <= _times[^1])
            {
                _states[^1] = state;
                if (_states.Count > 1 && _states[^2] == state)
                {
                    _times.RemoveAt(_times.Count - 1);
                    _states.RemoveAt(_states.Count - 1);
                }
            }
            else if (_states.Count == 0 || _states[^1] != state)
            {
                _times.Add(time);
                _states.Add(state);
            }
        }

        public LogicWave Build() => _times.Count == 0 ? Empty : new LogicWave([.. _times], [.. _states]);
    }
}
