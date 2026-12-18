using System.Diagnostics;
using System.Globalization;

namespace Melange.Controls;

/// <summary>Timings of recent frames, written by the UI and render threads.</summary>
internal sealed class FrameStats
{
    private readonly Lock _lock = new();
    private double _prepareMs, _paintMs, _fps;
    private long _lastFrame;

    public void Prepared(TimeSpan time)
    {
        lock (_lock)
        {
            var now = Stopwatch.GetTimestamp();
            if (_lastFrame != 0)
            {
                var interval = Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds;
                // Smoothed; pauses between interactions are not frames.
                if (interval < 0.5)
                {
                    _fps = _fps == 0 ? 1 / interval : (_fps * 0.9) + (0.1 / interval);
                }
            }

            _lastFrame = now;
            _prepareMs = time.TotalMilliseconds;
        }
    }

    public void Painted(TimeSpan time)
    {
        lock (_lock)
        {
            _paintMs = time.TotalMilliseconds;
        }
    }

    public string Text()
    {
        lock (_lock)
        {
            return string.Create(CultureInfo.InvariantCulture, $"prepare {_prepareMs:F1} ms, paint {_paintMs:F1} ms, {_fps:F0} fps");
        }
    }
}
