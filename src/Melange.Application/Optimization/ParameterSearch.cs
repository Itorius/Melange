using Melange.Analysis;

namespace Melange.Application.Optimization;

/// <summary>A value the search may change.</summary>
/// <param name="Start">What it is now.</param>
/// <param name="Min">The smallest it may be.</param>
/// <param name="Max">The largest it may be.</param>
/// <param name="Values">The values it can have.</param>
internal sealed record SearchVariable(double Start, double Min, double Max, PreferredValues Values = PreferredValues.Any);

/// <summary>One set of values that was simulated.</summary>
/// <param name="Values">The values, one per variable.</param>
/// <param name="Results">What the goals are about, one per goal.</param>
/// <param name="Cost">How far it is from the goals; zero for all of them reached exactly.</param>
/// <param name="IsMet">Whether every goal is reached.</param>
internal sealed record Trial(double[] Values, GoalValue[] Results, double Cost, bool IsMet);

/// <summary>
/// Finds values that reach goals with as few simulations as it can. From the present values it works out how each value
/// moves each result (a Jacobian by differences) and steps towards the goals (Levenberg-Marquardt), which ends at
/// the nearest solution. Only when that gets stuck does it look at values spread over the whole range and start again from the best. Parts that
/// come in a series are chosen last, from the combinations that should come closest. All of it is done in batches, because a
/// simulator runs many sets of values in one go much faster than one after the other, and without
/// random numbers, so that the same problem has the same answer every time.
/// </summary>
/// <param name="variables">What may change.</param>
/// <param name="goals">What to reach.</param>
/// <param name="limit">How many sets of values to simulate at most.</param>
/// <param name="simulate">Simulates sets of values and gives the results the goals are about, in the same order.</param>
/// <param name="progress">Told after each batch.</param>
internal sealed class ParameterSearch(
    IReadOnlyList<SearchVariable> variables,
    IReadOnlyList<OptimizationGoal> goals,
    int limit,
    Func<IReadOnlyList<double[]>, Task<IReadOnlyList<GoalValue[]>>> simulate,
    Action<int, Trial>? progress = null)
{
    private const int MaxSteps = 15;
    private const int SpreadBatch = 24;

    /// <summary>The largest number of combinations of preferred values that are looked at (not simulated) at once.</summary>
    private const int MaxCombinations = 60_000;

    private static readonly double[] Dampings = [1e-7, 1e-4, 1e-2, 0.1, 1, 10];
    private static readonly int[] Primes = [2, 3, 5, 7, 11, 13, 17, 19, 23, 29];

    private readonly Dictionary<string, Point> _known = [];
    private readonly double[]?[] _series = [.. variables.Select(v => v.Values == PreferredValues.Any ? null : PreferredSeries.Between(v.Values, v.Min, v.Max))];
    private Trial? _start;

    /// <summary>The point closest to the goals, whether or not its values are in the series asked for.</summary>
    private Point? _best;

    /// <summary>The closest one whose values all are.</summary>
    private Point? _allowed;

    /// <summary>How many sets of values were simulated.</summary>
    public int Simulations { get; private set; }

    /// <summary>A trial with its place in the search space, where every range goes from 0 to 1.</summary>
    private sealed record Point(double[] X, Trial Trial, double[] Signed, double[] Errors)
    {
        public double Cost => Trial.Cost;
    }

    /// <summary>The present values and the best that were found, which may be the present ones.</summary>
    public async Task<(Trial Start, Trial Best)> RunAsync()
    {
        // On its own: when not even this works, there is nothing to search from. It counts also when it is outside of the ranges.
        double[] now = [.. variables.Select(v => v.Start)];
        var results = (await simulate([now]).ConfigureAwait(false))[0];
        Simulations++;
        _start = new Trial(now, results, 0, false);
        var isInRange = variables.Zip(now).All(v => v.Second >= v.First.Min && v.Second <= v.First.Max);
        var first = Evaluate([.. variables.Select((v, i) => ToUnit(i, v.Start))], now, results);
        _start = first.Trial with { IsMet = first.Trial.IsMet && isInRange && IsInSeries(now) };
        progress?.Invoke(Simulations, _start);
        if (_start.IsMet)
        {
            return (_start, _start);
        }

        if (isInRange)
        {
            Add(first);
        }

        var free = variables.Select(_ => true).ToArray();
        var from = isInRange ? first : (await TryAsync([first.X]).ConfigureAwait(false)).FirstOrDefault();
        if (from is not null)
        {
            await DescendAsync(from, free).ConfigureAwait(false);
        }

        await SpreadAsync(free).ConfigureAwait(false);

        if (_series.Any(s => s is not null) && _best is not null)
        {
            await ChoosePreferredAsync(_best).ConfigureAwait(false);
        }

        // Nothing allowed was found within the limit: the present values stay.
        return (_start, _allowed?.Trial ?? _start);
    }

    /// <summary>Looks further away while the goals are not reached and it helps.</summary>
    private async Task SpreadAsync(bool[] free)
    {
        var index = 1;
        for (var fruitless = 0; fruitless < 2 && _best is not { Trial.IsMet: true } && Simulations < limit;)
        {
            var before = _best?.Cost ?? double.PositiveInfinity;
            var batch = Enumerable.Range(index, SpreadBatch).Select(i => variables.Select((_, v) => Halton(i, Primes[v])).ToArray()).ToList();
            index += SpreadBatch;
            var points = await TryAsync(batch).ConfigureAwait(false);
            foreach (var point in points.OrderBy(p => p.Cost).Take(3))
            {
                if (_best is { Trial.IsMet: true })
                {
                    break;
                }

                await DescendAsync(point, free).ConfigureAwait(false);
            }

            fruitless = _best is not null && _best.Cost < before * 0.99 ? 0 : fruitless + 1;
        }
    }

    /// <summary>Steps towards the goals from a point until it is there or gets no closer.</summary>
    private async Task<Point> DescendAsync(Point at, bool[] free)
    {
        for (var i = 0; i < MaxSteps && !IsGood(at) && Simulations < limit; i++)
        {
            var slopes = await SlopesAsync(at, free).ConfigureAwait(false);
            var steps = new List<double[]>();
            foreach (var damping in Dampings)
            {
                var x = StepFrom(at, slopes, free, damping);
                steps.Add(x);
                if (damping == Dampings[0])
                {
                    steps.Add([.. x.Zip(at.X, (a, b) => (a + b) / 2)]);
                }
            }

            var next = (await TryAsync(steps).ConfigureAwait(false)).MinBy(p => p.Cost);
            if (next is null || next.Cost >= at.Cost * 0.999)
            {
                break;
            }

            at = next;
        }

        return at;
    }

    /// <summary>Whether a point is close enough that another step is not worth a simulation: a tenth of what the goals allow.</summary>
    private static bool IsGood(Point point) => point.Trial.IsMet && point.Errors.All(e => Math.Abs(e) <= 0.1);

    private double[] StepFrom(Point at, double[][] slopes, bool[] free, double damping)
    {
        var moving = (bool[])free.Clone();
        var step = new double[variables.Count];

        // A value at the end of its range that wants to go further stays there, and the others make up for it.
        for (var again = true; again;)
        {
            step = LinearSolver.Step(slopes, at.Errors, moving, damping);
            again = false;
            for (var v = 0; v < step.Length; v++)
            {
                if (moving[v] && ((at.X[v] <= 0 && step[v] < 0) || (at.X[v] >= 1 && step[v] > 0)))
                {
                    moving[v] = false;
                    again = true;
                }
            }
        }

        // The slopes say little about places far away.
        var longest = step.Max(Math.Abs);
        var factor = longest > 0.4 ? 0.4 / longest : 1;
        return [.. at.X.Zip(step, (x, d) => Math.Clamp(x + (d * factor), 0, 1))];
    }

    /// <summary>How the error of each goal changes with each value; zero where it cannot be told, and for limits that are kept.</summary>
    private async Task<double[][]> SlopesAsync(Point at, bool[] free, bool counting = true)
    {
        var moved = new List<double[]>();
        for (var v = 0; v < variables.Count; v++)
        {
            if (free[v])
            {
                var h = IsLogarithmic(v) ? Math.Min(0.02 / Math.Log(variables[v].Max / variables[v].Min), 0.1) : 0.01;
                moved.Add(Moved(at.X, v, -h));
                moved.Add(Moved(at.X, v, h));
            }
        }

        await TryAsync(moved).ConfigureAwait(false);
        var slopes = goals.Select(_ => new double[variables.Count]).ToArray();
        for (int v = 0, i = 0; v < variables.Count; v++)
        {
            if (!free[v])
            {
                continue;
            }

            var low = Known(moved[i++]);
            var high = Known(moved[i++]);
            if (low is null || high is null || low.X[v] == high.X[v])
            {
                continue;
            }

            for (var g = 0; g < goals.Count; g++)
            {
                var slope = (high.Signed[g] - low.Signed[g]) / (high.X[v] - low.X[v]);
                slopes[g][v] = double.IsFinite(slope) && !(counting && at.Errors[g] == 0 && goals[g].Comparison != GoalComparison.Equal) ? slope : 0;
            }
        }

        return slopes;

        static double[] Moved(double[] x, int v, double by)
        {
            var moved = (double[])x.Clone();
            moved[v] = Math.Clamp(moved[v] + by, 0, 1);
            return moved;
        }
    }

    /// <summary>
    /// Goes from the best values to ones that can be bought. With more parts than goals many combinations are about as good, and
    /// rounding each value on its own misses them. So the slopes tell what every combination nearby should give,
    /// and those that should come closest are simulated.
    /// </summary>
    private async Task ChoosePreferredAsync(Point exact)
    {
        var fixedOnes = Enumerable.Range(0, variables.Count).Where(v => _series[v] is not null).ToArray();
        var free = variables.Select((_, v) => _series[v] is null).ToArray();
        var at = exact;
        for (var round = 0; round < 4 && Simulations < limit; round++)
        {
            var slopes = await SlopesAsync(at, [.. variables.Select(_ => true)], counting: false).ConfigureAwait(false);
            var points = (await TryAsync(Combinations(at, slopes, fixedOnes, free)).ConfigureAwait(false)).OrderBy(p => p.Cost).ToList();
            if (free.Any(f => f))
            {
                foreach (var point in points.Take(2))
                {
                    if (_allowed is { Trial.IsMet: true })
                    {
                        break;
                    }

                    await DescendAsync(point, free).ConfigureAwait(false);
                }
            }

            if (_allowed is null or { Trial.IsMet: true } || ReferenceEquals(at, _allowed))
            {
                break;
            }

            at = _allowed;
        }
    }

    private List<double[]> Combinations(Point at, double[][] slopes, int[] fixedOnes, bool[] free)
    {
        // As many neighbours on each side as there is time to look at.
        var reach = 1;
        while (reach < 24 && Math.Pow((2 * (reach + 1)) + 1, fixedOnes.Length) <= MaxCombinations)
        {
            reach++;
        }

        var choices = fixedOnes.Select(v =>
        {
            var units = _series[v]!.Select(value => ToUnit(v, value)).ToArray();
            var nearest = Enumerable.Range(0, units.Length).MinBy(i => Math.Abs(units[i] - at.X[v]));
            return units[Math.Max(nearest - reach, 0)..Math.Min(nearest + reach + 1, units.Length)];
        }).ToArray();

        var found = new PriorityQueue<double[], double>();
        var chosen = new int[fixedOnes.Length];
        while (true)
        {
            var x = (double[])at.X.Clone();
            for (var i = 0; i < chosen.Length; i++)
            {
                x[fixedOnes[i]] = choices[i][chosen[i]];
            }

            if (free.Any(f => f))
            {
                var step = LinearSolver.Step(slopes, Predicted(x), free, 1e-7);
                for (var v = 0; v < x.Length; v++)
                {
                    x[v] = Math.Clamp(x[v] + step[v], 0, 1);
                }
            }

            // Of two that should be as good, the nearer one, where the slopes are more to be trusted.
            var cost = Predicted(x).Sum(e => e * e) + (0.01 * x.Zip(at.X, (a, b) => (a - b) * (a - b)).Sum());
            found.Enqueue(x, -cost);
            if (found.Count > SpreadBatch)
            {
                found.Dequeue();
            }

            var digit = 0;
            while (digit < chosen.Length && ++chosen[digit] == choices[digit].Length)
            {
                chosen[digit++] = 0;
            }

            if (digit == chosen.Length)
            {
                break;
            }
        }

        // The likeliest first, in case the limit leaves room for only some.
        var best = new List<double[]>();
        while (found.TryDequeue(out var x, out _))
        {
            best.Insert(0, x);
        }

        return best;

        double[] Predicted(double[] x) =>
        [
            .. goals.Select((goal, g) => GoalError.Counting(goal, at.Signed[g] + slopes[g].Zip(x.Zip(at.X, (a, b) => a - b), (s, d) => s * d).Sum())),
        ];
    }

    /// <summary>Simulates the points that were not yet, as far as the limit allows, and gives those that are known then.</summary>
    private async Task<IReadOnlyList<Point>> TryAsync(IReadOnlyList<double[]> places)
    {
        var values = places.Select(ValuesAt).DistinctBy(KeyOf).ToList();
        var open = values.Where(v => !_known.ContainsKey(KeyOf(v))).Take(Math.Max(limit - Simulations, 0)).ToList();
        if (open.Count > 0)
        {
            var results = await simulate(open).ConfigureAwait(false);
            Simulations += open.Count;
            foreach (var (tried, result) in open.Zip(results))
            {
                Add(Evaluate([.. tried.Select((value, v) => ToUnit(v, value))], tried, result));
            }

            progress?.Invoke(Simulations, (_allowed is { Trial.IsMet: true } ? _allowed : _best)?.Trial ?? _start!);
        }

        return [.. values.Select(v => _known.GetValueOrDefault(KeyOf(v))).OfType<Point>()];
    }

    private void Add(Point point)
    {
        _known[KeyOf(point.Trial.Values)] = point;
        if (_best is null || point.Cost < _best.Cost)
        {
            _best = point;
        }

        if (IsInSeries(point.Trial.Values) && (_allowed is null || point.Cost < _allowed.Cost))
        {
            _allowed = point;
        }
    }

    private bool IsInSeries(double[] values) => _series.Zip(values).All(s => s.First is null || s.First.Contains(s.Second));

    private Point? Known(double[] place) => _known.GetValueOrDefault(KeyOf(ValuesAt(place)));

    private Point Evaluate(double[] x, double[] values, GoalValue[] results)
    {
        double[] signed = [.. goals.Select((g, i) => GoalError.Signed(g, results[i], _start!.Results[i]))];
        double[] errors = [.. goals.Select((g, i) => GoalError.Counting(g, signed[i]))];
        return new Point(x, new Trial(values, results, errors.Sum(e => e * e), goals.Select((g, i) => GoalError.IsMet(g, results[i], _start!.Results[i])).All(m => m)), signed, errors);
    }

    private bool IsLogarithmic(int v) => variables[v].Min > 0;

    private double ToUnit(int v, double value)
    {
        var (min, max) = (variables[v].Min, variables[v].Max);
        return Math.Clamp(IsLogarithmic(v) ? value <= 0 ? 0 : Math.Log(value / min) / Math.Log(max / min) : (value - min) / (max - min), 0, 1);
    }

    private double[] ValuesAt(double[] x) => [.. x.Select((u, v) => ValueAt(v, u))];

    /// <summary>The value at a place in the range, rounded to five digits, so that what is shown is what was simulated.</summary>
    private double ValueAt(int v, double u)
    {
        var (min, max) = (variables[v].Min, variables[v].Max);
        var value = IsLogarithmic(v) ? min * Math.Exp(u * Math.Log(max / min)) : min + (u * (max - min));
        return Math.Clamp(double.Parse(value.ToString("E4", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture), min, max);
    }

    private static string KeyOf(double[] values) => string.Join('|', values.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Evenly spread numbers from 0 to 1, the same every time.</summary>
    private static double Halton(int index, int radix)
    {
        double result = 0, part = 1;
        for (; index > 0; index /= radix)
        {
            part /= radix;
            result += part * (index % radix);
        }

        return result;
    }
}
