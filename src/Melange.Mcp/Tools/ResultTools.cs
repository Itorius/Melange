using System.ComponentModel;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Digital;
using Melange.Results.Measurements;
using Melange.Results.Spectra;
using Melange.Simulation;
using ModelContextProtocol.Server;

namespace Melange.Mcp.Tools;

/// <summary>Reading results. The answers are bounded: numbers about signals and a limited number of samples, never whole vectors.</summary>
internal sealed class ResultTools(ToolContext context)
{
    private const int MaxVectors = 200;
    private const int MaxSteps = 50;
    private const int MaxSignals = 16;
    private const int MaxRows = 1000;
    private const int MaxCrossings = 50;

    private const string RunHelp = "The run, as get_run_status names it; the newest when left out.";
    private const string PlotHelp = "The plot, when the run has several; the first when left out.";
    private const string StepHelp = "The number of the step, from 1, of a run with sweeps.";
    private const string SignalHelp = "Signals such as V(out), I(R1) or the digital D(clk), or formulas such as V(out)/V(in).";

    [McpServerTool(Name = "list_vectors", Title = "List result vectors", ReadOnly = true, OpenWorld = false)]
    [Description("What a run's results have: plots with their axis, steps, vectors and digital signals, and the values of the profile's measurements. For an operating point or a transfer function, also the values.")]
    public string ListVectors(
        [Description(RunHelp)] string? run = null,
        [Description("Only vectors whose name contains this.")] string? filter = null)
    {
        var info = context.Runs.Find(context.Folder, run);
        return AgentJson.Write(Summary(context.Runs, info, filter, MaxVectors));
    }

    [McpServerTool(Name = "get_vector_stats", Title = "Get signal statistics", ReadOnly = true, OpenWorld = false)]
    [Description("The minimum and maximum (and where), average, RMS and first and last value of signals, over the whole run or part of it. AC signals are given as magnitude in dB and phase in degrees.")]
    public string GetVectorStats(
        [Description(SignalHelp)] string[] signals,
        [Description("Where to start, on the x axis (seconds, hertz or the swept value).")] double? from = null,
        [Description("Where to stop.")] double? to = null,
        [Description(StepHelp)] int? step = null,
        [Description(RunHelp)] string? run = null,
        [Description(PlotHelp)] string? plot = null)
    {
        using var results = ResultView.Open(context, run, plot);
        results.RequireScale();
        var steps = Bounded(results.Steps(step));
        return AgentJson.Write(new
        {
            Run = RunTracker.NameOf(results.Run),
            Signals = Signals(signals).SelectMany(s => results.Quantities(results.Signal(s))).SelectMany(q => steps.Shown.Select(s =>
            {
                var stats = SignalStatistics.Measure(q.Samples, q.Steps[s.Index], from, to);
                return new
                {
                    Signal = q.Name,
                    Step = results.NameOf(s),
                    q.Unit,
                    stats?.Min,
                    stats?.MinAt,
                    stats?.Max,
                    stats?.MaxAt,

                    // An average of decibels or degrees means nothing.
                    Average = q.Samples.Vector.IsComplex || results.Plot.IsComplex ? null : stats?.Average,
                    Rms = q.Samples.Vector.IsComplex || results.Plot.IsComplex ? null : stats?.Rms,
                    stats?.First,
                    stats?.Last,
                    Problem = stats is null ? "There are no values in this range." : null,
                };
            })),
            steps.Note,
        });
    }

    [McpServerTool(Name = "sample_vectors", Title = "Sample signals", ReadOnly = true, OpenWorld = false)]
    [Description("Values of signals as a table over the x axis: evenly spread points, interpolated, on a logarithmic axis evenly spread in decades. Short peaks can fall between points: use envelope, which gives the lowest and highest value around each point, or get_vector_stats.")]
    public string SampleVectors(
        [Description(SignalHelp)] string[] signals,
        [Description("How many points, up to 1000.")] int points = 50,
        [Description("Where to start, on the x axis.")] double? from = null,
        [Description("Where to stop.")] double? to = null,
        [Description("Give the lowest and highest value around each point instead of the value at it.")] bool envelope = false,
        [Description("The number of the step, from 1, of a run with sweeps; the first when left out.")] int? step = null,
        [Description(RunHelp)] string? run = null,
        [Description(PlotHelp)] string? plot = null)
    {
        using var results = ResultView.Open(context, run, plot);
        var scale = results.RequireScale();
        var range = results.Steps(step ?? 1)[0];
        var columns = Signals(signals).SelectMany(s => results.Quantities(results.Signal(s))).ToList();
        if (range.Count == 0)
        {
            throw new ToolException("This step has no points.");
        }

        double first = scale[range.Start], last = scale[range.Start + range.Count - 1];
        var (low, high) = (Math.Max(from ?? double.NegativeInfinity, Math.Min(first, last)), Math.Min(to ?? double.PositiveInfinity, Math.Max(first, last)));
        if (!(low <= high))
        {
            throw new ToolException($"There are no values in this range: the axis goes from {Math.Min(first, last):G6} to {Math.Max(first, last):G6}.");
        }

        var count = Math.Clamp(points, 1, MaxRows);
        var logarithmic = results.Plot.IsLogScale && low > 0;
        var rows = new List<double?[]>();
        for (var i = 0; i < count; i++)
        {
            var x = At(i);
            rows.Add([x, .. columns.SelectMany(c => envelope ? Around(c, i) : [c.ValueAt(range, x)])]);
            if (low == high)
            {
                break;
            }
        }

        return AgentJson.Write(new
        {
            Run = RunTracker.NameOf(results.Run),
            Step = results.NameOf(range),
            Columns = new[] { WithUnit(scale.Name, scale.Unit) }.Concat(columns.SelectMany(c => envelope ? new[] { WithUnit($"{c.Name} min", c.Unit), WithUnit($"{c.Name} max", c.Unit) } : [WithUnit(c.Name, c.Unit)])),
            Rows = rows,
        });

        double At(double i)
        {
            var t = count == 1 ? 1 : Math.Clamp(i / (count - 1), 0, 1);
            return t == 0 ? low : t == 1 ? high : logarithmic ? low * Math.Pow(high / low, t) : low + (t * (high - low));
        }

        IEnumerable<double?> Around(Quantity quantity, int i)
        {
            var stats = SignalStatistics.Measure(quantity.Samples, quantity.Steps[range.Index], At(i - 0.5), At(i + 0.5));
            return [stats?.Min, stats?.Max];
        }
    }

    [McpServerTool(Name = "evaluate_expression", Title = "Evaluate expression", ReadOnly = true, OpenWorld = false)]
    [Description("The value of a formula over the results at given points of the x axis, such as V(out)/V(in) at 1000 Hz, for each step. Complex values are given in dB and degrees. Without points: for an operating point its value, otherwise the value at the end.")]
    public string EvaluateExpression(
        [Description("The formula, such as V(out)*I(R1) or db(V(out)/V(in)).")] string expression,
        [Description("Where on the x axis, in seconds, hertz or the swept value; up to 50 points.")] double[]? at = null,
        [Description(StepHelp)] int? step = null,
        [Description(RunHelp)] string? run = null,
        [Description(PlotHelp)] string? plot = null)
    {
        using var results = ResultView.Open(context, run, plot);
        var signal = results.Signal(expression);
        if (results.Plot.Scale is not { } scale)
        {
            return AgentJson.Write(new { Expression = expression, Values = Single(signal) });
        }

        var steps = Bounded(results.Steps(step));
        var quantities = results.Quantities(signal);
        return AgentJson.Write(new
        {
            Expression = expression,
            Run = RunTracker.NameOf(results.Run),
            Axis = WithUnit(scale.Name, scale.Unit),
            Values = steps.Shown.Where(s => s.Count > 0).SelectMany(s => (at is { Length: > 0 } ? at.Take(MaxSteps) : [scale[s.Start + s.Count - 1]]).Select(x => new
            {
                Step = results.NameOf(s),
                At = x,
                Values = quantities.Select(q => new { Name = quantities.Count > 1 ? q.Name : null, Value = q.ValueAt(s, x), q.Unit }),
            })),
            steps.Note,
        });
    }

    [McpServerTool(Name = "measure", Title = "Measure", ReadOnly = true, OpenWorld = false)]
    [Description("""
        Measures a signal, for each step:
        frequency_response: -3 dB cutoffs, unity gain, phase and gain margin of an AC result;
        crossings: where the signal crosses a level;
        changes: the state of a digital signal such as D(clk) at the start, and its first changes: 0, 1, x for unknown, z for high impedance;
        distortion: fundamental, harmonics and THD of a transient result;
        noise: the total noise of a noise result and the parts that add most to it (needs no signal).
        """)]
    public string Measure(
        [Description("frequency_response, crossings, changes, distortion or noise.")] string what,
        [Description("The signal, such as V(out), or a formula, such as V(out)/V(in).")] string? signal = null,
        [Description("The level, for crossings; for an AC signal in dB, and not needed for a digital one.")] double? level = null,
        [Description("The fundamental in Hz, for distortion; found in the signal when left out.")] double? fundamental = null,
        [Description(StepHelp)] int? step = null,
        [Description(RunHelp)] string? run = null,
        [Description(PlotHelp)] string? plot = null)
    {
        using var results = ResultView.Open(context, run, plot);
        var scale = results.RequireScale();
        var steps = Bounded(results.Steps(step));
        var measured = (what ?? "").ToLowerInvariant() switch
        {
            "frequency_response" => Response(),
            "crossings" => Crossings(),
            "changes" => Changes(),
            "distortion" => Distorted(),
            "noise" => Noise(),
            _ => throw new ToolException($"'{what}' is not a measurement. Use frequency_response, crossings, changes, distortion or noise."),
        };
        return AgentJson.Write(new { Run = RunTracker.NameOf(results.Run), Measured = what, Signal = signal, Results = measured, steps.Note });

        ResultVector Signal() => results.Signal(signal ?? throw new ToolException("Say which signal to measure, such as V(out)."));

        IEnumerable<object> Response()
        {
            var vector = Signal();
            if (!vector.IsComplex)
            {
                throw new ToolException("Only an AC result has a frequency response. Make a profile with .ac and run it.");
            }

            return FrequencyResponse.Measure(scale, vector, steps.Shown).Select(r => new
            {
                Step = results.NameOf(r.Step),
                LowerCutoffHz = r.LowerCutoff,
                UpperCutoffHz = r.UpperCutoff,
                UnityGainHz = r.UnityGain,
                PhaseMarginDegrees = r.PhaseMargin,
                PhaseCrossoverHz = r.PhaseCrossover,
                GainMarginDb = r.GainMargin,
                Note = r.LowerCutoff is null && r.UpperCutoff is null ? "There is no -3 dB point in the simulated range." : null,
            });
        }

        IEnumerable<object> Crossings()
        {
            var vector = Signal();
            var at = level ?? (vector.Kind == VectorKind.Digital ? 0.5 : throw new ToolException("Say which level the signal has to cross."));
            var quantity = results.Quantities(vector)[0];
            return steps.Shown.Select(s =>
            {
                var (found, total) = CrossingsOf(quantity.Samples, quantity.Steps[s.Index], at);
                return new { Step = results.NameOf(s), Count = total, Crossings = found.Select(c => new { At = c.X, Edge = c.Rises ? "rise" : "fall" }) };
            });
        }

        IEnumerable<object> Changes()
        {
            var digital = Signal().Storage as DigitalStorage ?? throw new ToolException("That is not a digital signal. list_vectors has those there are, such as D(clk).");
            return steps.Shown.Select(s =>
            {
                var wave = digital.Signal.Runs[s.Index];
                return new
                {
                    Step = results.NameOf(s),
                    Count = Math.Max(wave.Count - 1, 0),
                    Changes = Enumerable.Range(0, Math.Min(wave.Count, MaxCrossings)).Select(i => new { At = wave.Times[i], State = wave.States[i].ToText() }),
                };
            });
        }

        IEnumerable<object> Distorted()
        {
            if (fundamental is { } f && !(f > 0 && double.IsFinite(f)))
            {
                throw new ToolException("The fundamental is a frequency above 0.");
            }

            var spectrum = SpectrumPlot.Of(results.Plot, new SpectrumSettings(Fundamental: fundamental), out var problem) ?? throw new ToolException(problem ?? "This result has no spectrum.");
            var unit = Signal().Unit;
            return Distortion.Measure(spectrum, Signal()).OfType<Distortion>().Where(d => steps.Shown.Contains(d.Step)).Select(d => new
            {
                Step = results.NameOf(d.Step),
                FundamentalHz = d.Fundamental,
                ThdPercent = d.Thd * 100,
                d.Mean,
                d.Periods,
                Unit = unit,
                Harmonics = d.Harmonics.Select(h => new { h.Order, h.Amplitude }),
            }).ToList() is { Count: > 0 } list ? list : throw new ToolException("The signal has no fundamental here: nothing alternates, or the run is shorter than a period.");
        }

        IEnumerable<object> Noise() => NoiseSummary.Measure(results.Plot).Where(n => steps.Shown.Contains(n.Step)).Select(n => new
        {
            Step = results.NameOf(n.Step),
            FromHz = n.Start,
            ToHz = n.Stop,
            OutputVoltsRms = n.Output,
            InputRms = n.Input,
            InputUnit = n.Input is null ? null : n.InputUnit,
            Largest = n.Shares.Take(10).Select(s => new { s.Vector.Name, VoltsRms = s.Total, PercentOfPower = s.Share * 100 }),
        }).ToList() is { Count: > 0 } list ? list : throw new ToolException("This is not a noise result. Make a profile with .noise and run it.");
    }

    /// <summary>What a run has to read, for the tools that end with a result.</summary>
    internal static object Summary(RunTracker runs, RunInfo info, string? filter = null, int most = 60)
    {
        using var dataset = runs.Open(info);
        return new
        {
            Run = RunTracker.NameOf(info),
            Plots = dataset.Plots.Select(p =>
            {
                var vectors = p.Vectors.Concat(p.Digital.Select(d => p.Find(d.Name)!)).Where(v => string.IsNullOrWhiteSpace(filter) || v.Name.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                return new
                {
                    p.Name,
                    p.Kind,
                    Points = p.PointCount,
                    Axis = p.Scale is { Length: > 0 } scale && p.Steps is [{ Count: > 0 } step, ..]
                        ? new { scale.Name, scale.Unit, From = scale[step.Start], To = scale[step.Start + step.Count - 1], Logarithmic = p.IsLogScale ? true : (bool?)null } : null,
                    Steps = p.IsStepped ? p.Steps.Take(MaxSteps).Select(s => new { Step = s.Index + 1, s.Parameters }) : null,
                    StepCount = p.IsStepped ? p.Steps.Count : (int?)null,
                    Vectors = p.Scale is null ? null : vectors.Take(most).Select(v => v.Name),
                    Values = p.Scale is null && p.PointCount > 0 ? vectors.Take(most).ToDictionary(v => v.Name, Single) : null,
                    MoreVectors = vectors.Count > most ? $"{vectors.Count - most} more; list_vectors with a filter finds them." : null,
                };
            }).ToList(),
            Measurements = SchematicTools.Any(dataset.Measurements.Take(MaxVectors).Select(m => new
            {
                m.Name,
                Step = m.Step + 1,
                Value = m.IsComplex ? null : m.Value,
                Db = m.IsComplex ? m.Value : null,
                m.Phase,
                m.At,
                Failed = m.Failed ? true : (bool?)null,
            })),
        };
    }

    /// <summary>The one value of a vector without an axis.</summary>
    private static object Single(ResultVector vector) => vector.Length == 0 ? "no value"
        : vector.IsComplex ? new { vector.GetComplex(0).Magnitude, PhaseDegrees = vector.GetComplex(0).Phase * 180 / Math.PI, vector.Unit }
        : vector.Storage is DigitalStorage digital && double.IsNaN(vector[0]) ? digital.StateAt(0)?.ToText() ?? "no value"
        : new { Value = vector[0], vector.Unit };

    private static string[] Signals(string[] signals) => signals is { Length: > 0 and <= MaxSignals } ? signals : throw new ToolException($"Give one to {MaxSignals} signals, such as V(out).");

    private static (IReadOnlyList<StepRange> Shown, string? Note) Bounded(IReadOnlyList<StepRange> steps) => steps.Count > MaxSteps
        ? ([.. steps.Take(MaxSteps)], $"Only the first {MaxSteps} of {steps.Count} steps. Ask for others one by one with step.")
        : (steps, null);

    private static string WithUnit(string name, string unit) => unit.Length > 0 ? $"{name} [{unit}]" : name;

    private static (List<(double X, bool Rises)> Found, int Total) CrossingsOf(TraceSamples samples, StepRange step, double level)
    {
        var found = new List<(double, bool)>();
        var total = 0;
        (double X, double Y)? before = null;
        var x = new double[Math.Min(step.Count, 1 << 14)];
        var y = new double[x.Length];
        for (var at = 0; at < step.Count; at += x.Length)
        {
            var count = Math.Min(x.Length, step.Count - at);
            samples.ReadX(step.Start + at, x.AsSpan(0, count));
            samples.ReadY(step.Start + at, y.AsSpan(0, count));
            for (var i = 0; i < count; i++)
            {
                // A value on the level itself belongs to the crossing only when the signal goes on to the other side.
                if (!double.IsFinite(y[i]) || y[i] == level)
                {
                    continue;
                }

                if (before is var (x0, y0) && y0 < level != y[i] < level)
                {
                    total++;
                    if (found.Count < MaxCrossings)
                    {
                        found.Add((x0 + ((level - y0) / (y[i] - y0) * (x[i] - x0)), y[i] > level));
                    }
                }

                before = (x[i], y[i]);
            }
        }

        return (found, total);
    }
}
