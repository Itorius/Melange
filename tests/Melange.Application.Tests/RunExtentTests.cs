using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core.Units;
using Melange.Netlist;
using Melange.Results;
using Melange.Simulation;

namespace Melange.Application.Tests;

public class RunExtentTests
{
    private static Plot Plot(double[] x, int[]? starts = null, bool log = false)
    {
        starts ??= [0];
        return new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage(x)), [],
            [.. starts.Select((s, i) => new StepRange(i, s, (i + 1 < starts.Length ? starts[i + 1] : x.Length) - s, new Dictionary<string, double>()))], false, log);
    }

    [Fact]
    public void The_fraction_counts_time_and_steps()
    {
        Assert.Equal(0.25, new RunExtent(0, 4).FractionOf(Plot([0, 1])));
        Assert.Equal((1 + 0.5) / 4, new RunExtent(0, 4, 4).FractionOf(Plot([0, 4, 0, 2], [0, 2])));
        Assert.Equal(0.5, new RunExtent(4, 0).FractionOf(Plot([4, 2])));
        Assert.Equal(0.5, new RunExtent(1, 100).FractionOf(Plot([1, 10], log: true))!.Value, 12);

        // More steps than the profile asks for, from a .step typed on the sheet.
        Assert.Null(new RunExtent(0, 4).FractionOf(Plot([0, 4, 0, 2], [0, 2])));
    }

    [Fact]
    public void A_transient_that_saves_late_may_count_from_its_start_or_from_zero()
    {
        var extent = new RunExtent(3, 5);
        Assert.Equal((3, 5), extent.RangeOf(Plot([3, 4])));
        Assert.Equal((0, 2), extent.RangeOf(Plot([0, 1])));
        Assert.Equal(0.5, extent.FractionOf(Plot([0, 1])));
    }

    [Fact]
    public void It_comes_from_the_profile()
    {
        var tran = new SimulationProfile("t", new Tran(new Time(5), Start: new Time(1)));
        Assert.Equal(new RunExtent(1, 5), SimulationService.ExtentOf(tran, null));
        var swept = tran with
        {
            Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R", [1, 2, 3]), ParameterSweep.Linear(SweepTargetKind.Parameter, "C", 0, 1, 0.1)],
        };
        Assert.Equal(33, SimulationService.ExtentOf(swept, null)!.Steps);
        Assert.Equal(101, SimulationService.ExtentOf(tran, new ToleranceRuns(101, ImmutableArray<TolerancePart>.Empty))!.Steps);
        Assert.Null(SimulationService.ExtentOf(new SimulationProfile("op", new OperatingPoint()), null));
    }
}
