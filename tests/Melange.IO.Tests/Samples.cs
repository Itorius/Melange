using Melange.Analysis;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Schematic;

namespace Melange.IO.Tests;

internal static class Samples
{
    public static Sheet Sheet()
    {
        var resistor = ComponentRef.Parse("melange-basic:resistor");
        return new Sheet(ObjectId.NewId(), "Top").With(
        [
            new ComponentInstance(ObjectId.NewId(), resistor, "R1", new GridPoint(320, 160), Orientation.R90,
                PropertyBag.Create(("value", "4k7"), ("tc1", "0.01"))),
            new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:capacitor"), "C1", new GridPoint(-16, 0), Orientation.M270,
                PropertyBag.Create(("value", "100n"))),
            new Wire(ObjectId.NewId(), new GridPoint(320, 128), new GridPoint(480, 128)),
            new NetLabel(ObjectId.NewId(), new GridPoint(480, 128), "out"),
            new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "VCC", LabelScope.Global) { Origin = LabelOrigin.TopRight, Vertical = true },
            new Port(ObjectId.NewId(), new GridPoint(0, 64), "in", PortDirection.Input) { Pin = new GridPoint(0, 32) },
            new TextItem(ObjectId.NewId(), new GridPoint(0, 200), "RC low-pass, fc ≈ 338 Hz \"quoted\""),
            new Directive(ObjectId.NewId(), new GridPoint(0, 240), ".param R=1k"),
        ]);
    }

    public static IReadOnlyList<SimulationProfile> Profiles() =>
    [
        new SimulationProfile("Startup", new Tran(new Time(1e-3), new Time(1e-6), new Time(0), new Time(1e-7), UseInitialConditions: true))
        {
            Saves = ["V(out)", "I(R1)"],
        }.WithOption("reltol", "1e-4"),
        new SimulationProfile("Ramp", new Tran(new Time(1e-3), Startup: true)),
        new SimulationProfile("Bode", new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(10e6))) { CompressWaveforms = true },
        new SimulationProfile("Hiss", new Noise("V(out)", "V1", AcSweepType.Decade, 20, new Frequency(10), new Frequency(100e3)))
        {
            Measurements = [new RangeMeasurement("total", RangeStatistic.Integral, "V(onoise)")],
        },
        new SimulationProfile("Spots", Noise.List("V(out)", "V1", [new Frequency(1e4), new Frequency(60)])),
        new SimulationProfile("RF", new SParameters(AcSweepType.Linear, 101, new Frequency(1e6), new Frequency(1e9), Noise: true)),
        new SimulationProfile("Gain", new TransferFunction("V(out)", "V1")),
        new SimulationProfile("Mains", Ac.List([new Frequency(50)])),
        new SimulationProfile("Divider sweep", new DcSweep("V1", 0, 5, 0.1)),
        new SimulationProfile("Bias", new OperatingPoint()),
        new SimulationProfile("Measured", new Tran(new Time(1e-3)))
        {
            Measurements =
            [
                new RangeMeasurement("vavg", RangeStatistic.Average, "V(out)", 1e-4, 2e-4),
                new RangeMeasurement("vpp", RangeStatistic.PeakToPeak, "V(out)"),
                new RangeMeasurement("q", RangeStatistic.Integral, "I(R1)", From: 1e-4),
                new ValueAtMeasurement("v1", "V(out)", 5e-4),
                new ValueWhenMeasurement("vw", "V(in)", new Crossing("V(out)", 0.5, CrossingEdge.Fall, null)),
                new IntervalMeasurement("trise", new Crossing("V(out)", 0.1, CrossingEdge.Rise), new Crossing("V(out)", 0.9, CrossingEdge.Cross, 3)),
            ],
        },
        new SimulationProfile("Spread", new Ac(AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e3)))
        {
            Tolerance = new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = 50, Seed = 7, Distribution = ToleranceDistribution.Normal, Resistors = 0.1, Inductors = null },
        },
        new SimulationProfile("Stepped bias", new OperatingPoint())
        {
            Sweeps =
            [
                ParameterSweep.List(SweepTargetKind.Parameter, "R", [1e3, 2.2e3]),
                ParameterSweep.Linear(SweepTargetKind.Source, "V1", 5, 1, -1),
                ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "C", SweepSpacing.Octave, 1e-9, 1e-6, 3),
            ],
            Measurements = [new ValueAtMeasurement("vout", "V(out)")],
        },
    ];
}
