using Melange.App.ViewModels;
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
            Assert.Equal(data.Plots[0].Steps.Count, vm.Traces.Count);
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

        vm.Find("I(R1)")!.IsPlotted = true;
        await vm.Loaded;
        Assert.Equal("", vm.YUnit);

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
    public async Task Ac_vectors_are_plotted_in_dB()
    {
        using var data = LTspiceRawReader.Open(Fixtures.LTspice("ac.raw"));
        var vm = new PlotViewModel(data.Plots[0], new PyramidCache());

        vm.PlotDefault();
        await vm.Loaded;

        Assert.Equal(TraceQuantity.MagnitudeDb, Assert.Single(vm.Traces).Source.Quantity);
        Assert.Equal("dB", vm.YUnit);
        Assert.Equal("Hz", vm.XUnit);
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
}
