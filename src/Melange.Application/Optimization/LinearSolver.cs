namespace Melange.Application.Optimization;

/// <summary>Damped least squares for the few unknowns of an optimization.</summary>
internal static class LinearSolver
{
    /// <summary>
    /// The step <c>d</c> that makes <c>|r + J d|² + damping |d|²</c> smallest over the columns in <paramref name="free"/>;
    /// the others stay zero. With more unknowns than equations it is about the shortest of the steps that do.
    /// </summary>
    /// <param name="jacobian">By row (goal), then column (unknown).</param>
    /// <param name="residuals">One per row.</param>
    /// <param name="free">The unknowns that may move.</param>
    /// <param name="damping">Relative to the largest diagonal of <c>JᵀJ</c>.</param>
    public static double[] Step(double[][] jacobian, double[] residuals, bool[] free, double damping)
    {
        var columns = Enumerable.Range(0, free.Length).Where(c => free[c]).ToArray();
        var n = columns.Length;
        var step = new double[free.Length];
        var a = new double[n, n + 1];
        var scale = 0.0;
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                a[i, j] = jacobian.Sum(row => row[columns[i]] * row[columns[j]]);
            }

            for (var row = 0; row < residuals.Length; row++)
            {
                a[i, n] -= jacobian[row][columns[i]] * residuals[row];
            }

            scale = Math.Max(scale, a[i, i]);
        }

        if (scale == 0)
        {
            return step;
        }

        for (var i = 0; i < n; i++)
        {
            a[i, i] += damping * scale;
        }

        // Gaussian elimination with pivoting; the damping keeps the matrix regular.
        for (var i = 0; i < n; i++)
        {
            var pivot = Enumerable.Range(i, n - i).MaxBy(r => Math.Abs(a[r, i]));
            if (a[pivot, i] == 0)
            {
                return new double[free.Length];
            }

            for (var c = i; c <= n; c++)
            {
                (a[i, c], a[pivot, c]) = (a[pivot, c], a[i, c]);
            }

            for (var r = i + 1; r < n; r++)
            {
                var factor = a[r, i] / a[i, i];
                for (var c = i; c <= n; c++)
                {
                    a[r, c] -= factor * a[i, c];
                }
            }
        }

        for (var i = n - 1; i >= 0; i--)
        {
            var sum = a[i, n];
            for (var c = i + 1; c < n; c++)
            {
                sum -= a[i, c] * step[columns[c]];
            }

            step[columns[i]] = sum / a[i, i];
        }

        return step;
    }
}
