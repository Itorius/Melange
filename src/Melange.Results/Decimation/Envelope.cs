namespace Melange.Results.Decimation;

/// <summary>
/// The lowest and highest value of several curves in every pixel column: the band that all runs of a tolerance analysis
/// stay in. Curves are added one after the other, as the points <see cref="Decimator"/> gives for the same columns, and may
/// have different x values. Between its points a curve is a straight line on the screen, as it is drawn.
/// </summary>
public sealed class Envelope
{
    private readonly double[] _low;
    private readonly double[] _high;

    /// <param name="columns">The number of columns.</param>
    public Envelope(int columns)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        _low = new double[columns];
        _high = new double[columns];
        Array.Fill(_low, double.PositiveInfinity);
        Array.Fill(_high, double.NegativeInfinity);
    }

    public int Columns => _low.Length;

    /// <summary>The lowest value per column; infinite where no curve is.</summary>
    public ReadOnlySpan<double> Low => _low;

    /// <summary>The highest value per column; minus infinite where no curve is.</summary>
    public ReadOnlySpan<double> High => _high;

    /// <summary>Widens the band to hold a curve.</summary>
    /// <param name="points">Its points, with x rising or falling.</param>
    /// <param name="column">Where an x is on the screen, in columns from the left edge: 0 to <see cref="Columns"/> is visible.</param>
    public void Add(TracePoints points, Func<double, double> column)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(column);
        var xs = points.X;
        var ys = points.Y;
        double lastX = double.NaN, lastY = double.NaN;
        for (var i = 0; i < xs.Length; i++)
        {
            double x = column(xs[i]), y = ys[i];
            if (double.IsFinite(x) && double.IsFinite(y))
            {
                Include(x, y);
                if (!double.IsNaN(lastX))
                {
                    IncludeLine(lastX, lastY, x, y);
                }

                (lastX, lastY) = (x, y);
            }
            else
            {
                lastX = double.NaN;
            }
        }
    }

    /// <summary>Includes a line where it crosses from one column to the next; its ends are included already.</summary>
    private void IncludeLine(double x0, double y0, double x1, double y1)
    {
        if (x1 < x0)
        {
            (x0, y0, x1, y1) = (x1, y1, x0, y0);
        }

        var last = (int)Math.Min(Math.Floor(x1), Columns);
        for (var edge = (int)Math.Max(Math.Ceiling(x0), 0); edge <= last; edge++)
        {
            var y = x1 > x0 ? y0 + ((edge - x0) / (x1 - x0) * (y1 - y0)) : y1;
            Include(edge - 1, y);
            Include(edge, y);
        }
    }

    private void Include(double x, double y)
    {
        // The right edge belongs to the last column.
        var k = x == Columns ? Columns - 1 : (int)Math.Floor(Math.Clamp(x, -1, Columns + 1));
        if (k >= 0 && k < Columns)
        {
            _low[k] = Math.Min(_low[k], y);
            _high[k] = Math.Max(_high[k], y);
        }
    }
}
