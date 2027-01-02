using System.Globalization;
using Melange.IO;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Digital;
using Melange.Results.Expressions;
using Melange.Simulation;

namespace Melange.Mcp;

/// <summary>Something to read along the axis of a plot.</summary>
/// <param name="Name">What it is called in answers.</param>
/// <param name="Unit">Its unit.</param>
/// <param name="Samples">Its points. Those of a digital signal are its own.</param>
/// <param name="Steps">Where each step of the plot is in them, by its index.</param>
internal sealed record Quantity(string Name, string Unit, TraceSamples Samples, IReadOnlyList<StepRange> Steps)
{
    public double? ValueAt(StepRange step, double x) => TraceLookup.ValueAt(Samples, Steps[step.Index].Start, Steps[step.Index].Count, x) is { } value && double.IsFinite(value) ? value : null;
}

/// <summary>The open results of a run, with one of its plots chosen. Dispose it to close the file.</summary>
internal sealed class ResultView : IDisposable
{
    private const int MaxDepth = 16;

    private readonly Dataset _dataset;
    private readonly IReadOnlyList<NamedExpression> _expressions;

    private ResultView(RunInfo run, Dataset dataset, Plot plot, IReadOnlyList<NamedExpression> expressions)
    {
        Run = run;
        _dataset = dataset;
        Plot = plot;
        _expressions = expressions;
    }

    public RunInfo Run { get; }

    public Plot Plot { get; }

    /// <summary>The impedances of the RF ports, in the order of their numbers.</summary>
    public IReadOnlyList<double> PortImpedances => _dataset.PortImpedances;

    public static ResultView Open(ToolContext context, string? run, string? plot)
    {
        var info = context.Runs.Find(context.Folder, run);
        var dataset = context.Runs.Open(info);
        try
        {
            var plots = dataset.Plots;
            var picked = plots.Count == 0 ? throw new ToolException($"The run {RunTracker.NameOf(info)} has no results.")
                : string.IsNullOrWhiteSpace(plot) ? plots[0]
                : plots.FirstOrDefault(p => string.Equals(p.Name, plot, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ToolException($"The run has no plot '{plot}'. It has: {string.Join(", ", plots.Select(p => p.Name))}.");
            return new ResultView(info, dataset, picked, context.Session.Project.Expressions);
        }
        catch
        {
            dataset.Dispose();
            throw;
        }
    }

    public ResultVector RequireScale() => Plot.Scale ?? throw new ToolException($"{Plot.Name} has one value per vector and no axis. list_vectors gives the values.");

    /// <summary>A vector by name, a named expression of the project, or a formula over them.</summary>
    public ResultVector Signal(string text) => Signal(text, 0);

    private ResultVector Signal(string text, int depth)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ToolException("Give a signal, such as V(out), or a formula, such as V(out)/V(in).");
        }

        if (Find(text.Trim(), depth) is { } vector)
        {
            return vector;
        }

        if (TraceExpression.TryParse(text, Plot, out var expression, out var problem, name => Find(name, depth)))
        {
            return expression!.Vector;
        }

        throw new ToolException($"'{text}': {problem!.Message} list_vectors has the names there are. Formulas take + - * / ** and the functions {string.Join(", ", TraceExpression.Functions.Order(StringComparer.Ordinal))}.");
    }

    private ResultVector? Find(string name, int depth)
    {
        // ngspice has no brackets in names: there, D[3] of a bus is D_3_.
        if ((Plot.Find(name) ?? Plot.Find(name.Replace('[', '_').Replace(']', '_'))) is { } vector)
        {
            return vector;
        }

        // A formula may use other named ones, and by mistake itself.
        return _expressions.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } named ? null
            : depth < MaxDepth ? Signal(named.Formula, depth + 1)
            : throw new ToolException($"The expression {name} uses itself.");
    }

    /// <summary>The step with a number from 1; all when none is given.</summary>
    public IReadOnlyList<StepRange> Steps(int? number) => number is not { } n ? Plot.Steps
        : n >= 1 && n <= Plot.Steps.Count ? [Plot.Steps[n - 1]]
        : throw new ToolException($"There is no step {n}. The run has {Plot.Steps.Count.ToString(CultureInfo.InvariantCulture)}, counted from 1.");

    /// <summary>What a step is called in answers; null when the run has only one.</summary>
    public object? NameOf(StepRange step) => Plot.IsStepped ? new { Step = step.Index + 1, step.Parameters } : null;

    /// <summary>What there is to read of a vector: itself, or for a complex one its magnitude in dB and its phase in degrees.</summary>
    public IReadOnlyList<Quantity> Quantities(ResultVector vector)
    {
        var scale = RequireScale();
        return DigitalCurve.Of(Plot, vector) is { } digital ? [new Quantity(vector.Name, vector.Unit, new TraceSamples(digital.Scale, digital.Values), digital.Steps)] : vector.IsComplex
            ?
            [
                new($"{vector.Name} magnitude", "dB", new TraceSamples(scale, vector, TraceQuantity.MagnitudeDb), Plot.Steps),
                new($"{vector.Name} phase", "°", new TraceSamples(scale, ContinuousPhase.Of(vector, Plot.Steps)), Plot.Steps),
            ]
            : [new(vector.Name, vector.Unit, new TraceSamples(scale, vector), Plot.Steps)];
    }

    public void Dispose() => _dataset.Dispose();
}
