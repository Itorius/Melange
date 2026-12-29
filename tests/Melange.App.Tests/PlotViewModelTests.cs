using Melange.App.ViewModels;
using Melange.Controls.Plotting;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.LTspice;

namespace Melange.App.Tests;

public sealed class PlotViewModelTests
{
    public static TheoryData<string> AllFixtures() =>
        [.. Directory.GetFiles(Path.GetDirectoryName(Fixtures.LTspice("tran.raw"))!, "*.raw").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public async Task Every_fixture_plots_or_shows_a_table(string fixture)
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice(fixture));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());

        if (vm.HasScale)
        {
            vm.Vectors[0].IsPlotted = true;
            await vm.Loaded;
            Assert.NotEmpty(vm.Traces);
            // Steps of a single point each (a stepped operating point) make one curve together.
            var steps = data.Plots[0].Steps;
            Assert.Equal((steps.Any(s => s.Count > 1) ? steps.Count : 1) * (vm.Vectors[0].Vector.IsComplex ? 2 : 1), vm.Traces.Count);
            Assert.Equal(steps.Sum(s => s.Count) * (vm.Vectors[0].Vector.IsComplex ? 2 : 1), vm.Traces.Sum(t => t.Count));
            Assert.Null(vm.Message);
        }
        else
        {
            Assert.Equal(data.Plots[0].Vectors.Count, vm.Rows.Count);
            Assert.All(vm.Rows, r => Assert.False(string.IsNullOrEmpty(r.Value)));
        }
    }

    [Fact]
    public async Task Checking_and_unchecking_vectors_adds_and_removes_traces()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());

        vm.PlotDefault();
        await vm.Loaded;
        Assert.Equal(["V(out)"], vm.Traces.Select(t => t.Name));
        Assert.Equal("V", vm.YUnit);
        Assert.Equal("s", vm.XUnit);

        vm.Find("V(in)")!.IsPlotted = true;
        await vm.Loaded;
        Assert.Equal(["V(out)", "V(in)"], vm.Traces.Select(t => t.Name));
        Assert.NotEqual(vm.Traces[0].Color, vm.Traces[1].Color);

        // A second unit gets the right axis, a third a plot below.
        vm.Find("I(R1)")!.IsPlotted = true;
        await vm.Loaded;
        Assert.Equal(("V", "A", ""), (vm.YUnit, vm.Y2Unit, vm.Y3Unit));
        Assert.Equal([PlotAxis.Left, PlotAxis.Left, PlotAxis.Right], vm.Traces.Select(t => t.Axis));
        Assert.Equal(["", "", "right axis"], vm.Legend.Select(v => v.AxisNote));
        Assert.False(vm.ShowsTwoPanes);
        vm.ExpressionText = "V(out)*I(R1)";
        vm.SubmitExpressionCommand.Execute(null);
        await vm.Loaded;
        Assert.Equal(("V", "A", "W"), (vm.YUnit, vm.Y2Unit, vm.Y3Unit));
        Assert.Equal(PlotAxis.Below, vm.Traces[^1].Axis);
        vm.RemoveExpressionCommand.Execute(vm.Vectors[0]);

        vm.Find("V(out)")!.IsPlotted = false;
        vm.Find("I(R1)")!.IsPlotted = false;
        await vm.Loaded;
        Assert.Equal(["V(in)"], vm.Traces.Select(t => t.Name));
        Assert.Equal(["V(in)"], vm.Legend.Select(v => v.Name));
        Assert.Equal("V", vm.YUnit);
    }

    [Fact]
    public async Task The_legend_hides_and_shows_traces()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());
        vm.PlotDefault();
        await vm.Loaded;
        var output = vm.Find("V(out)")!;

        output.ToggleHiddenCommand.Execute(null);
        await vm.Loaded;
        Assert.Empty(vm.Traces);
        Assert.Single(vm.Legend);

        output.ToggleHiddenCommand.Execute(null);
        await vm.Loaded;
        Assert.Single(vm.Traces);
    }

    [Fact]
    public void The_filter_narrows_the_vector_list()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());

        vm.Filter = "i(";
        Assert.Equal(["I(C1)", "I(R1)", "I(V1)"], vm.Vectors.Select(v => v.Name));

        vm.Filter = "";
        Assert.Equal(5, vm.Vectors.Count);
    }

    [Fact]
    public async Task Ac_vectors_are_plotted_as_magnitude_and_phase_on_a_log_axis()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("ac.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());

        vm.PlotDefault();
        await vm.Loaded;

        Assert.True(vm.XLogarithmic);
        Assert.True(vm.CanUseLogX);
        Assert.Equal(2, vm.Traces.Count);
        var (magnitude, phase) = (vm.Traces[0], vm.Traces[1]);
        Assert.Equal(TraceQuantity.MagnitudeDb, magnitude.Source.Quantity);
        Assert.Equal(PlotAxis.Left, magnitude.Axis);
        Assert.Equal("°", phase.Source.Vector.Unit);
        Assert.True(vm.HasPhase);
        Assert.True(vm.StackedAxes);
        Assert.Equal(PlotAxis.Right, phase.Axis);
        Assert.True(phase.Dashed);
        Assert.Same(phase, magnitude.Paired);
        Assert.Equal("dB", vm.YUnit);
        Assert.Equal("°", vm.Y2Unit);
        Assert.Equal("Hz", vm.XUnit);

        // An RC low-pass (1 kOhm, 100 nF): -3 dB and -45 degrees at 1/(2 pi R C).
        var corner = 1 / (2 * Math.PI * 1e3 * 100e-9);
        var readout = CursorReadout.Compute(magnitude, corner, corner * 10, "Hz", "dB", "°");
        Assert.Equal(-3.01, readout.Y1!.Value, 1);
        Assert.Equal(-45, readout.Paired!.Value.Y1!.Value, 0);
        Assert.Equal(-20.04 + 3.01, readout.Dy!.Value, 0);
    }

    [Fact]
    public void A_linear_sweep_starts_with_a_linear_axis()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());

        Assert.False(vm.XLogarithmic);
        Assert.False(vm.CanUseLogX);
    }

    [Fact]
    public void Operating_point_values_have_units()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("op.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());

        Assert.False(vm.HasScale);
        Assert.Contains(vm.Rows, r => r.Name == "V(out)" && r.Value.EndsWith('V'));
        Assert.Equal(AnalysisKind.OperatingPoint, vm.Plot.Kind);
    }

    [Fact]
    public async Task Stepped_runs_get_a_colour_each_and_their_parameter_values()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("stepped.raw"));
        var log = LTspiceLogReader.Read(Fixtures.LTspice("stepped.log"));
        using var stepped = LTspiceLogReader.WithStepParameters(data, log);
        var vm = new PlotViewModel(stepped.Plots[0], new PyramidCache());

        Assert.True(vm.IsStepped);
        Assert.Equal(["r=1k", "r=2k", "r=4k"], vm.Steps.Select(s => s.Label));

        vm.PlotDefault();
        await vm.Loaded;
        Assert.True(vm.ColoursBySteps);
        Assert.Equal(["V(out) r=1k", "V(out) r=2k", "V(out) r=4k"], vm.Traces.Select(t => t.Label));
        Assert.Equal(3, vm.Traces.Select(t => t.Color).Distinct().Count());
        Assert.Equal(vm.Steps.Select(s => s.Step.Start), vm.Traces.Select(t => t.Start));

        vm.Steps[1].IsSelected = false;
        await vm.Loaded;
        Assert.Equal(["V(out) r=1k", "V(out) r=4k"], vm.Traces.Select(t => t.Label));

        // Two vectors: colours tell the vectors apart, steps share them.
        vm.Find("V(in)")!.IsPlotted = true;
        await vm.Loaded;
        Assert.False(vm.ColoursBySteps);
        Assert.Equal(4, vm.Traces.Count);
        Assert.Equal(2, vm.Traces.Select(t => t.Color).Distinct().Count());

        vm.SelectAllStepsCommand.Execute(false);
        await vm.Loaded;
        Assert.Empty(vm.Traces);
        vm.SelectAllStepsCommand.Execute(true);
        await vm.Loaded;
        Assert.Equal(6, vm.Traces.Count);
    }

    [Fact]
    public void Steps_without_a_log_are_numbered()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("stepped.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());

        Assert.Equal(["Step 1", "Step 2", "Step 3"], vm.Steps.Select(s => s.Label));
    }

    [Fact]
    public async Task A_vector_that_cannot_be_read_is_reported_and_the_others_still_plot()
    {
        var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());
        vm.PlotDefault();
        await vm.Loaded;

        // The file is closed (as when another result replaces it) before V(in) is read.
        data.Dispose();
        vm.Find("V(in)")!.IsPlotted = true;
        await vm.Loaded;

        Assert.Equal(["V(out)"], vm.Traces.Select(t => t.Name));
        Assert.StartsWith("Could not read V(in)", vm.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_expression_is_plotted_edited_and_removed()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());
        vm.Rename(name => name == "V(in)" ? "V(Vin+)" : null);

        vm.ExpressionText = "V(Vin+)-V(out)";
        vm.SubmitExpressionCommand.Execute(null);
        await vm.Loaded;
        Assert.Equal(["V(Vin+)-V(out)"], vm.Traces.Select(t => t.Name));
        Assert.Equal("V", vm.YUnit);
        Assert.Equal("", vm.ExpressionText);
        Assert.True(vm.Vectors[0].IsExpression);
        Assert.Equal(["V(in)", "V(out)"], vm.Vectors[0].References);
        var colour = vm.Legend[0].Color;

        // A mistake keeps the text and plots nothing new.
        vm.ExpressionText = "V(nope)*2";
        vm.SubmitExpressionCommand.Execute(null);
        Assert.Equal("These results have no V(nope).", vm.ExpressionProblem);
        Assert.Equal("V(nope)*2", vm.ExpressionText);
        Assert.Single(vm.Legend);
        vm.CancelExpressionCommand.Execute(null);
        Assert.Null(vm.ExpressionProblem);

        // Editing replaces it in place, with its colour.
        vm.PlotDefault();
        vm.EditExpressionCommand.Execute(vm.Vectors[0]);
        Assert.Equal("V(Vin+)-V(out)", vm.ExpressionText);
        vm.ExpressionText = "(V(Vin+)-V(out))*I(R1)";
        vm.SubmitExpressionCommand.Execute(null);
        await vm.Loaded;
        Assert.Equal(["(V(Vin+)-V(out))*I(R1)", "V(out)"], vm.Legend.Select(v => v.Name));
        Assert.Equal(colour, vm.Legend[0].Color);
        Assert.Equal(["(V(Vin+)-V(out))*I(R1)"], vm.Expressions);

        // A plain vector is not made into an expression.
        vm.ExpressionText = "v(OUT)";
        vm.SubmitExpressionCommand.Execute(null);
        Assert.Single(vm.Expressions);
        Assert.Equal(2, vm.Legend.Count);

        vm.RemoveExpressionCommand.Execute(vm.Vectors[0]);
        await vm.Loaded;
        Assert.Empty(vm.Expressions);
        Assert.Equal(["V(out)"], vm.Traces.Select(t => t.Name));
    }

    [Fact]
    public async Task An_expression_these_results_cannot_evaluate_is_kept_and_marked()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());
        vm.RestoreExpressions(["V(gone)*2", "V(out)*2", "V(out)*2"]);
        vm.Find("V(gone)*2")!.IsPlotted = true;
        vm.Find("V(out)*2")!.IsPlotted = true;
        await vm.Loaded;

        Assert.Equal(["V(gone)*2", "V(out)*2"], vm.Expressions);
        Assert.Equal("These results have no V(gone).", vm.Find("V(gone)*2")!.Problem);
        Assert.False(vm.Find("V(out)*2")!.HasProblem);
        Assert.Equal(2, vm.Traces.Count);
    }

    [Fact]
    public async Task An_ac_ratio_is_plotted_in_db_with_its_phase_and_db_itself_as_a_plain_trace()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("ac.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());
        vm.ExpressionText = "V(out)/V(in)";
        vm.SubmitExpressionCommand.Execute(null);
        await vm.Loaded;
        Assert.Equal(2, vm.Traces.Count);
        Assert.Equal(("dB", "°"), (vm.YUnit, vm.Y2Unit));

        vm.RemoveExpressionCommand.Execute(vm.Vectors[0]);
        vm.ExpressionText = "db(V(out)/V(in))";
        vm.SubmitExpressionCommand.Execute(null);
        await vm.Loaded;
        Assert.Single(vm.Traces);
        Assert.Equal(("dB", ""), (vm.YUnit, vm.Y2Unit));
    }

    [Fact]
    public async Task Cursors_on_an_AC_result_measure_its_bandwidth_and_margins()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("ac.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());
        vm.PlotDefault();
        vm.CursorVector = "V(out)";
        await vm.Loaded;
        await vm.Measured;
        Assert.False(vm.HasResponse);

        vm.ShowCursors = true;
        await vm.Measured;
        var row = Assert.Single(vm.Response);
        Assert.Equal("", row.Step);
        Assert.StartsWith("1.59", row.Bandwidth, StringComparison.Ordinal);
        Assert.EndsWith("kHz", row.Bandwidth, StringComparison.Ordinal);
        Assert.Equal((ResponseRow.None, ResponseRow.None, ResponseRow.None), (row.UnityGain, row.PhaseMargin, row.GainMargin));

        vm.CursorVector = null;
        await vm.Measured;
        Assert.False(vm.HasResponse);
    }

    [Fact]
    public void Response_rows_say_where_the_margins_are_and_name_both_ends_of_a_band()
    {
        var step = new StepRange(0, 0, 1, new Dictionary<string, double>());
        var row = ResponseRow.Of("R=1k", new Melange.Results.Measurements.FrequencyResponse(step, 1000, 11000, 2e6, 0.05, 3e6, -12.3, false));

        Assert.Equal(new ResponseRow("R=1k", "10kHz (1kHz to 11kHz)", "2MHz", "0.05° at 2MHz", "-12.3dB at 3MHz"), row);
        Assert.Equal("from 1kHz", ResponseRow.Of("", new Melange.Results.Measurements.FrequencyResponse(step, 1000, null, null, null, null, null, false)).Bandwidth);
    }
}
