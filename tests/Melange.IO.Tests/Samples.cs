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
            new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "VCC", LabelScope.Global),
            new Port(ObjectId.NewId(), new GridPoint(0, 64), "in", PortDirection.Input),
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
        new SimulationProfile("Bode", new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(10e6))) { CompressWaveforms = true },
        new SimulationProfile("Divider sweep", new DcSweep("V1", 0, 5, 0.1)),
        new SimulationProfile("Bias", new OperatingPoint()),
    ];
}
