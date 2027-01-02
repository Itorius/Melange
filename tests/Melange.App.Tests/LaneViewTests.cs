using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Controls.Plotting;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Digital;
using static Melange.Results.Digital.LogicState;

namespace Melange.App.Tests;

/// <summary>Digital signals, buses and voltages as logic in the results.</summary>
public sealed class LaneViewTests
{
    private static LogicWave Wave(params (double, LogicState)[] changes)
    {
        var wave = new LogicWave.Builder();
        foreach (var (time, state) in changes)
        {
            wave.Add(time, state);
        }

        return wave.Build();
    }

    /// <summary>A ramp from 0 to 5 V in 5 s, and a counter of two bits that counts every second.</summary>
    private static Plot Counter(int steps = 1, string parameter = "k", double delay = 0)
    {
        double[] t = [.. Enumerable.Range(0, steps).SelectMany(_ => Enumerable.Range(0, 6)).Select(i => (double)i)];
        return new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage(t)),
            [new ResultVector("V(out)", VectorKind.Voltage, new FakeBackend.Storage(t))],
            [.. Enumerable.Range(0, steps).Select(s => new StepRange(s, s * 6, 6, steps == 1 ? new Dictionary<string, double>() : new Dictionary<string, double> { [parameter] = s }))], isComplex: false)
        {
            Digital =
            [
                new DigitalSignal("q1", 5, [.. Enumerable.Range(0, steps).Select(s => Wave((0, Unknown), (1 + s + delay, Low), (2.5 + s, High)))]),
                new DigitalSignal("q0", 5, [.. Enumerable.Range(0, steps).Select(s => Wave((0, Unknown), (1 + s + delay, Low), (1.5 + s, High), (2.5 + s, Low), (3.5 + s, High)))]),
            ],
        };
    }

    private static async Task<PlotViewModel> ShowAsync(Plot plot, params string[] names)
    {
        var vm = new PlotViewModel(plot, new PyramidCache());
        await PlotAsync(vm, names);
        return vm;
    }

    private static async Task PlotAsync(PlotViewModel vm, params string[] names)
    {
        foreach (var name in names)
        {
            vm.Find(name)!.IsPlotted = true;
            await vm.Loaded;
        }
    }

    [Fact]
    public async Task A_digital_signal_has_a_lane_and_no_axis()
    {
        var vm = await ShowAsync(Counter(), "D(q1)", "V(out)");

        Assert.Equal(["V(out)"], vm.Traces.Select(t => t.Name));
        var lane = Assert.Single(vm.Lanes);
        Assert.Equal(("D(q1)", "", 5, vm.Legend[0].Color), (lane.Label, lane.Detail, lane.End, lane.Color));
        Assert.Equal(("V", "", "x", "1"), (vm.YUnit, vm.Y2Unit, lane.TextAt(0.5), lane.TextAt(3)));
        Assert.True(vm.HasPicture);

        vm.Legend[0].IsHidden = true;
        await vm.Loaded;
        Assert.Empty(vm.Lanes);
    }

    [Fact]
    public async Task A_voltage_is_shown_as_logic_with_a_threshold_that_can_be_changed()
    {
        var vm = await ShowAsync(Counter(), "V(out)");
        Assert.True(vm.CanShowAsLogic(vm.Find("V(out)")!));
        Assert.False(vm.CanShowAsLogic(vm.Find("D(q0)")!));

        await vm.ShowAsLogicAsync(vm.Find("V(out)")!);
        await vm.Loaded;

        Assert.Equal(["logic(V(out), 2.5)"], vm.Expressions);
        Assert.Equal([0, 2.5], Assert.Single(vm.Lanes).Wave.Times.ToArray());
        Assert.Single(vm.Traces);

        vm.EditExpressionCommand.Execute(vm.Find("logic(V(out), 2.5)"));
        vm.ExpressionText = "high = logic(V(out), 4)";
        vm.SubmitExpressionCommand.Execute(null);
        await vm.Loaded;
        Assert.Equal(("high", 4), (Assert.Single(vm.Lanes).Name, vm.Lanes[0].Wave.Times[1]));
    }

    [Fact]
    public async Task A_bus_of_the_schematic_is_plotted_as_a_number()
    {
        ResultVector Voltage(string name, params double[] values) => new($"V({name})", VectorKind.Voltage, new FakeBackend.Storage(values));
        double[] time = [0, 1, 2, 3];
        var digital = new DigitalSignal("q[1]", 5, [Wave((0, Low), (2, High))]);
        PlotViewModel Show(AnalysisKind kind, params ResultVector[] vectors) => new(new Plot("plot", kind, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage(time)), vectors,
            [new StepRange(0, 0, 4, new Dictionary<string, double>())], false) { Digital = [digital, new DigitalSignal("q[0]", 5, [Wave((0, High))])] }, new PyramidCache());
        var (d1, d0, flat) = (Voltage("d[1]", 0, 0, 3, 3), Voltage("d[0]", 0, 3, 0, 3), Voltage("other", 0, 0, 0, 0));

        // One threshold for all of its nets, also for one that never changes.
        Assert.Equal("hex(logic(V(d[1:0]), 1.5))", await Bus("V(d[1])", "V(d[0])"));
        Assert.Equal("hex(D(q[1:0]))", await Bus("D(q[1])", "D(q[0])"));
        Assert.Equal("hex(logic(V(other), 1.5), logic(0, 1), D(q[1]), logic(V(d[1]), 1.5))", await Bus("V(other)", null, "D(q[1])", "V(d[1])"));
        Assert.Equal("hex(logic(V(other), 500m))", await Bus("V(other)"));

        var point = new PlotViewModel(new Plot("Operating Point", AnalysisKind.OperatingPoint, null, [Voltage("d[1]", 3)], [new StepRange(0, 0, 1, new Dictionary<string, double>())], false), new PyramidCache());
        Assert.StartsWith("A bus is plotted as a number", point.ShowBusOf([point.Find("V(d[1])")]), StringComparison.Ordinal);

        async Task<string> Bus(params string?[] names)
        {
            var vm = Show(AnalysisKind.Transient, d1, d0, flat);
            Assert.Null(vm.ShowBusOf([.. names.Select(n => n is null ? null : vm.Find(n)!)]));
            await vm.Loaded;
            Assert.Null(vm.Message);
            var lane = Assert.Single(vm.Lanes);

            // The name of the bus is enough beside a lane with one bus.
            Assert.Equal(lane.Name.Contains(',', StringComparison.Ordinal) && !lane.Name.Contains(':', StringComparison.Ordinal) ? lane.Name : names[0]![2] + "[1:0]", lane.Label);
            return lane.Name;
        }
    }

    [Fact]
    public async Task Shown_signals_become_a_bus_in_any_format()
    {
        var vm = await ShowAsync(Counter(), "D(q1)");
        Assert.False(vm.CanShowBus);
        await PlotAsync(vm, "D(q0)");

        vm.ShowBus();
        await vm.Loaded;

        Assert.Equal(["D(q1)", "D(q0)", "hex(D(q1), D(q0))"], vm.Lanes.Select(l => l.Name));
        var bus = vm.Legend[2];
        Assert.Equal((BusFormat.Hexadecimal, null), (PlotViewModel.FormatOf(bus), PlotViewModel.FormatOf(vm.Legend[0])));
        Assert.Equal(["x", "0", "1", "2", "3"], Texts());

        vm.SetFormat(bus, BusFormat.Binary);
        await vm.Loaded;
        Assert.Equal(("bin(D(q1), D(q0))", bus.Color), (vm.Legend[2].Name, vm.Legend[2].Color));
        Assert.Equal(["xx", "00", "01", "10", "11"], Texts());

        // With a name it stays the same item.
        vm.EditExpressionCommand.Execute(vm.Legend[2]);
        vm.ExpressionText = "count = " + vm.ExpressionText;
        vm.SubmitExpressionCommand.Execute(null);
        vm.SetFormat(vm.Legend[2], BusFormat.Decimal);
        await vm.Loaded;
        Assert.Equal(["count = dec(D(q1), D(q0))"], vm.Expressions);
        Assert.Equal(["x", "0", "1", "2", "3"], Texts());

        IEnumerable<string> Texts() => Enumerable.Range(0, vm.Lanes[2].Wave.Count).Select(vm.Lanes[2].Wave.TextAt);
    }

    [Fact]
    public async Task Each_step_has_a_lane_and_a_tolerance_analysis_the_run_that_is_looked_at()
    {
        var vm = await ShowAsync(Counter(3), "D(q1)", "D(q0)");
        Assert.Equal(6, vm.Lanes.Count);
        Assert.Equal([1, 2, 3], vm.Lanes.Take(3).Select(l => l.Wave.Times[1]));
        Assert.Equal(vm.Steps.Select(s => s.Label), vm.Lanes.Take(3).Select(l => l.Detail));

        vm.Steps[1].IsSelected = false;
        await vm.Loaded;
        Assert.Equal(4, vm.Lanes.Count);

        vm = await ShowAsync(Counter(3, Melange.Netlist.ToleranceRuns.RunParameter), "D(q1)");
        Assert.Single(vm.Lanes);
        vm.PickedRun = vm.Steps[2];
        await vm.Loaded;
        Assert.Equal([1, 3], vm.Lanes.Select(l => l.Wave.Times[1]));
    }

    [Fact]
    public async Task Another_run_has_lanes_of_its_own()
    {
        var vm = await ShowAsync(Counter(), "D(q1)");

        vm.CompareWith([new ComparedPlot(new PlotViewModel(Counter(delay: 0.25), new PyramidCache()), "14:02")]);
        await vm.Loaded;

        Assert.Equal([("", 1), ("14:02", 1.25)], vm.Lanes.Select(l => (l.Detail, l.Wave.Times[1])));
        vm.CompareWith([]);
        await vm.Loaded;
        Assert.Single(vm.Lanes);
    }

    [Fact]
    public async Task Lanes_wait_for_the_end_of_a_run()
    {
        var vm = new PlotViewModel(Counter(), new PyramidCache());
        vm.Follow((0, 5));
        vm.RestoreExpressions(["logic(V(out), 2.5)"]);
        await PlotAsync(vm, "V(out)", "D(q1)", "logic(V(out), 2.5)");
        Assert.Equal((1, 2), (vm.Traces.Count, vm.Lanes.Count));
        Assert.All(vm.Lanes, l => Assert.Equal(0, l.Wave.Count));

        vm.EndLive();
        await vm.Loaded;

        Assert.Equal([3, 2], vm.Lanes.Select(l => l.Wave.Count));
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task The_view_draws_lanes_and_reads_them_at_the_cursors(string theme) => Headless.RunAsync(async () =>
    {
        var vm = await ShowAsync(Counter(), "V(out)", "D(q1)", "D(q0)");
        vm.ShowBus();
        await vm.Loaded;
        vm.ShowCursors = true;
        var window = new Window { Width = 900, Height = 480, Content = new PlotView { DataContext = vm } };
        window.RequestedThemeVariant = theme == "dark" ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        window.Show();
        window.Settle();
        var plot = window.GetVisualDescendants().OfType<WaveformPlot>().Single();
        (plot.Cursor1, plot.Cursor2) = (1, 3);
        window.Settle();

        Assert.Equal(3, plot.Lanes!.Count);
        var rows = window.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.Name == "ReadoutRows").Items.OfType<ReadoutRow>().ToList();
        Assert.Contains(new ReadoutRow("Cursor 2", "3s, 3V"), rows);
        Assert.Contains(new ReadoutRow("hex(D(q1), D(q0))", "0 → 2"), rows);
        using var frame = window.CaptureRenderedFrame() as WriteableBitmap;
        Screenshots.Save(frame!, $"lanes-view-{theme}");
        window.Close();
    });

    [Fact]
    public Task The_menu_of_a_vector_offers_what_can_be_done_with_it() => Headless.RunAsync(async () =>
    {
        var vm = await ShowAsync(Counter(), "V(out)", "D(q1)", "D(q0)");
        vm.ShowBus();
        await vm.Loaded;

        Assert.Equal(["Show as logic"], Offered("V(out)"));
        Assert.Equal(["Show signals as a bus"], Offered("D(q1)"));
        Assert.Equal(["Show signals as a bus", "Write in", "Edit", "Name…", "Remove"], Offered("hex(D(q1), D(q0))"));

        IEnumerable<string> Offered(string name)
        {
            var row = new VectorItem { DataContext = vm.Find(name) };
            var window = new Window { Width = 300, Height = 200, Content = new DockPanel { Children = { new ExpressionBox { DataContext = vm }, row } } };
            window.Show();
            window.Settle();
            var panel = row.GetVisualDescendants().OfType<DockPanel>().First();
            panel.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs());
            List<string> offered = [.. panel.ContextMenu!.IsOpen ? panel.ContextMenu.Items.OfType<MenuItem>().Where(m => m.IsVisible).Select(m => (string)m.Header!) : []];
            window.Close();
            return offered;
        }
    });
}
