using System.ComponentModel;
using System.Text;
using Melange.Application;
using Melange.Controls.Export;
using Melange.Controls.Plotting;
using Melange.Controls.Schematic;
using Melange.Controls.Theme;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Digital;
using Melange.Results.Measurements;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Melange.Mcp.Tools;

/// <summary>Pictures of sheets and plots, drawn as the app draws them.</summary>
internal sealed class PictureTools(ToolContext context)
{
    private const int MaxTraces = 60;

    [McpServerTool(Name = "render_sheet", Title = "Draw sheet", ReadOnly = true, OpenWorld = false)]
    [Description("A picture of a sheet, to check how it looks: whether parts, wires or texts lie over each other.")]
    public async Task<ContentBlock> RenderSheet(
        [Description("The sheet's name or id; not needed when the project has one sheet.")] string? sheet = null,
        [Description("png or svg.")] string format = "png")
    {
        RequireFormat(format);
        var picture = await context.Host.InvokeAsync(() =>
        {
            var view = context.View();
            var on = view.Sheet(sheet);
            return SchematicCanvas.PictureOf(on, view.Catalog, $"{context.Session.Project.Name} - {on.Name}") ?? throw new ToolException($"{on.Name} is empty.");
        }).ConfigureAwait(false);
        return Write(picture, format);
    }

    [McpServerTool(Name = "render_plot", Title = "Draw plot", ReadOnly = true, OpenWorld = false)]
    [Description("A picture of signals from a run. AC signals are drawn as magnitude over phase (a Bode plot), or in the complex plane (a Nyquist plot, and a Smith chart for S-parameters). Signals in up to three units get an axis each. Digital signals such as D(clk) get a lane each below the others, a voltage too as logic(V(out), 2.5), which is high from 2.5 V on. hex(D(q1), D(q0)) is a lane with their value, the most significant signal first; also dec and bin.")]
    public async Task<ContentBlock> RenderPlot(
        [Description("Signals such as V(out) or I(R1), or formulas such as V(out)/V(in).")] string[] signals,
        [Description("Where to start, on the x axis.")] double? from = null,
        [Description("Where to stop.")] double? to = null,
        [Description("The number of the step, from 1, of a run with sweeps; all when left out.")] int? step = null,
        [Description("The run, as get_run_status names it; the newest when left out.")] string? run = null,
        [Description("The plot, when the run has several; the first when left out.")] string? plot = null,
        [Description("png or svg.")] string format = "png",
        [Description("Draw AC signals as a Nyquist plot, and S-parameters such as S11 as a Smith chart. from and to are then the lowest and highest frequency; a loop gain that is large at low frequencies hides what happens around -1 unless from leaves those out.")] bool nyquist = false)
    {
        RequireFormat(format);
        if (signals is not { Length: > 0 })
        {
            throw new ToolException("Give at least one signal, such as V(out).");
        }

        using var results = ResultView.Open(context, run, plot);
        var scale = results.RequireScale();
        var steps = results.Steps(step);
        var vectors = signals.Select(results.Signal).ToList();
        if (vectors.Count * steps.Count > MaxTraces)
        {
            throw new ToolException($"That is {vectors.Count * steps.Count} traces; a picture holds {MaxTraces}. Choose a step or fewer signals.");
        }

        if (nyquist)
        {
            return await RenderNyquistAsync(results, vectors, steps, from, to, format).ConfigureAwait(false);
        }

        // The first unit goes left, the second right and the third in a plot below, as in the app.
        var isBode = vectors.Exists(v => v.IsComplex);
        var units = (isBode ? ["dB", "°"] : Array.Empty<string>()).Concat(vectors.Where(v => LogicLane.Of(v) is null).Select(UnitOf)).Distinct().ToList();
        if (units.Count > 3)
        {
            throw new ToolException($"These signals have {units.Count} units ({string.Join(", ", units)}); a picture holds three. Draw them separately.");
        }

        var bySteps = steps.Count > 1 && vectors.Count == 1;
        var traces = new List<PlotTrace>();
        var lanes = new List<PlotLane>();
        var legend = new List<PlotLegendEntry>();
        for (var i = 0; i < vectors.Count; i++)
        {
            var vector = vectors[i];
            if (LogicLane.Of(vector) is { } logic)
            {
                for (var s = 0; s < steps.Count; s++)
                {
                    var end = steps[s].Count == 0 ? 0 : Math.Max(scale[steps[s].Start], scale[steps[s].Start + steps[s].Count - 1]);
                    lanes.Add(new PlotLane(vector.Name, TracePalette.Colors[(bySteps ? s : i) % TracePalette.Colors.Count], logic.Read(scale, steps[s]), end) { Detail = steps.Count > 1 ? StepText(steps[s]) : "" });
                }

                legend.AddRange(lanes.TakeLast(bySteps ? steps.Count : 1).Select(l => new PlotLegendEntry(bySteps ? l.ToString() : l.Label, l.Color)));
                continue;
            }

            var values = MinMaxPyramid.Build(new TraceSamples(scale, vector, vector.IsComplex ? TraceQuantity.MagnitudeDb : TraceQuantity.Real));
            var phase = vector.IsComplex ? MinMaxPyramid.Build(new TraceSamples(scale, ContinuousPhase.Of(vector, results.Plot.Steps))) : null;
            var axis = units.IndexOf(UnitOf(vector)) switch { 0 => PlotAxis.Left, 1 => PlotAxis.Right, _ => PlotAxis.Below };
            for (var s = 0; s < steps.Count; s++)
            {
                var color = TracePalette.Colors[(bySteps ? s : i) % TracePalette.Colors.Count];
                var paired = phase is null ? null : new PlotTrace(vector.Name, color, phase, steps[s].Start, steps[s].Count) { Axis = PlotAxis.Right, Dashed = true, Thickness = 1 };
                traces.Add(new PlotTrace(vector.Name, color, values, steps[s].Start, steps[s].Count) { Axis = axis, Paired = paired });
                if (paired is not null)
                {
                    traces.Add(paired);
                }

                if (bySteps || s == 0)
                {
                    legend.Add(new PlotLegendEntry(bySteps ? $"{vector.Name} {StepText(steps[s])}" : vector.Name, color));
                }
            }
        }

        var title = $"{context.Session.Project.Name} - {results.Run.Profile}";
        var picture = await context.Host.InvokeAsync(() =>
        {
            var control = new WaveformPlot
            {
                XUnit = scale.Unit,
                YUnit = units.ElementAtOrDefault(0) ?? "",
                Y2Unit = units.ElementAtOrDefault(1) ?? "",
                Y3Unit = units.ElementAtOrDefault(2) ?? "",
                StackedAxes = isBode,
                XLogarithmic = results.Plot.IsLogScale,
                Traces = traces,
                Lanes = lanes,
            };
            control.AutoScale();
            var (low, high) = (from ?? control.XRange.Min, to ?? control.XRange.Max);
            if (!(low < high) || (control.XLogarithmic && low <= 0))
            {
                throw new ToolException("The range to draw must go from a lower to a higher value.");
            }

            control.XRange = new AxisRange(low, high);
            control.AutoScaleY();
            return control.ToPicture(title, legend, isBode ? ["Dashed: phase"] : []);
        }).ConfigureAwait(false);
        return Write(picture, format);
    }

    private async Task<ContentBlock> RenderNyquistAsync(ResultView results, List<ResultVector> vectors, IReadOnlyList<StepRange> steps, double? from, double? to, string format)
    {
        if (vectors.Find(v => !v.IsComplex) is { } real)
        {
            throw new ToolException($"{real.Name} is not complex, so it has no Nyquist plot. Use signals of an AC analysis.");
        }

        var (low, high) = (from ?? double.NegativeInfinity, to ?? double.PositiveInfinity);
        if (!(low < high))
        {
            throw new ToolException("The range to draw must go from a lower to a higher value.");
        }

        var scale = results.RequireScale();
        var bySteps = steps.Count > 1 && vectors.Count == 1;
        var traces = new List<PlotTrace>();
        var legend = new List<PlotLegendEntry>();
        for (var i = 0; i < vectors.Count; i++)
        {
            var values = MinMaxPyramid.Build(new TraceSamples(scale, vectors[i], TraceQuantity.MagnitudeDb));
            for (var s = 0; s < steps.Count; s++)
            {
                var color = TracePalette.Colors[(bySteps ? s : i) % TracePalette.Colors.Count];
                var inside = Enumerable.Range(steps[s].Start, steps[s].Count).Where(k => scale[k] >= low && scale[k] <= high).ToList();
                if (inside.Count > 1)
                {
                    traces.Add(new PlotTrace(vectors[i].Name, color, values, inside[0], inside.Count));
                }

                if (bySteps || s == 0)
                {
                    legend.Add(new PlotLegendEntry(bySteps ? $"{vectors[i].Name} {StepText(steps[s])}" : vectors[i].Name, color));
                }
            }
        }

        if (traces.Count == 0)
        {
            throw new ToolException("There are no points between these frequencies.");
        }

        var smith = results.Plot.Kind == AnalysisKind.SParameters ? new SmithChart(results.PortImpedances) : null;
        if (smith is not null && vectors.Find(v => v.Unit.Length > 0) is { } withUnit)
        {
            throw new ToolException($"{withUnit.Name} is in {withUnit.Unit}, and a Smith chart shows reflections such as S11.");
        }

        var isInverted = smith is null && FrequencyResponse.Measure(scale, vectors[0], steps).Any(r => r.IsInverted && (r.PhaseMargin ?? r.GainMargin) is not null);
        var title = $"{context.Session.Project.Name} - {results.Run.Profile} {(smith is null ? "Nyquist" : "Smith chart")}";
        var picture = await context.Host.InvokeAsync(() => new NyquistPlot { Smith = smith, Traces = traces, CriticalPoint = isInverted ? 1 : -1 }.ToPicture(title, legend,
        [
            smith is null ? "Faint: at negative frequencies. The dashed circle is a gain of 1" : "The grid is the impedance as a multiple of the port's",
            .. isInverted ? [$"{vectors[0].Name} was measured inverted, so the point to stay clear of is +1 instead of -1."] : Array.Empty<string>(),
        ])).ConfigureAwait(false);
        return Write(picture, format);
    }

    private static string UnitOf(ResultVector vector) => vector.IsComplex ? "dB" : vector.Unit;

    private static string StepText(StepRange step) => step.Parameters.Count > 0
        ? string.Join(' ', step.Parameters.Select(p => $"{p.Key}={ResultsService.Format(p.Value)}"))
        : $"step {step.Index + 1}";

    private static void RequireFormat(string format)
    {
        if (format is not ("png" or "svg"))
        {
            throw new ToolException($"'{format}' is not a picture format here. Use png or svg.");
        }
    }

    private static ContentBlock Write(Picture picture, string format)
    {
        using var stream = new MemoryStream();
        if (format == "svg")
        {
            PictureFile.WriteSvg(stream, picture);
            return new TextContentBlock { Text = Encoding.UTF8.GetString(stream.ToArray()) };
        }

        PictureFile.WritePng(stream, picture);
        return ImageContentBlock.FromBytes(stream.ToArray(), "image/png");
    }
}
