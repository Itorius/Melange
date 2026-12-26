using Melange.Analysis;
using Melange.Application;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Results;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Parts whose models come from the installed LTspice library run without a directive. Skipped where LTspice is not installed.</summary>
[Trait("Requires", "ltspice")]
public sealed class LTspiceModelTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));
    private readonly LTspiceBackend _backend = new();
    private readonly LibraryCatalog _catalog = LibraryCatalog.CreateBasic();
    private readonly List<SheetObject> _objects = [];

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private async Task<SimulatorInstallation> InstallationAsync()
    {
        var installation = (await _backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        var library = LTspiceLibrarySource.For(installation, null, null);
        Assert.SkipWhen(library is null, "LTspice or its library is not installed.");
        _catalog.Add(library!);
        return installation!;
    }

    /// <summary>A part with a label on each pin; null leaves the pin open.</summary>
    private void Part(string reference, string designator, string?[] nets, params (string, string)[] properties)
    {
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse(reference), designator, new GridPoint(_objects.Count * 1000, 0)) { Properties = PropertyBag.Create(properties) };
        _objects.Add(part);
        foreach (var (pin, net) in _catalog.Find(reference)!.Pins.Zip(nets))
        {
            if (net is not null)
            {
                _objects.Add(new NetLabel(ObjectId.NewId(), part.Position + pin.Position, net));
            }
        }
    }

    private async Task<Plot> RunAsync(SimulatorInstallation installation, SimulationAnalysis analysis)
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main").With(_objects);
        var session = DocumentSession.New(new Project("models") { Schematic = SchematicDocument.Empty.AddSheet(sheet), Profiles = [new SimulationProfile("Run", analysis)] });
        session.Save(Path.Combine(_folder, "models.mproj"));
        var result = await new SimulationService(new NetlistService(_catalog)).RunAsync(session, "Run", _backend, installation, new SimulationRunOptions(TimeSpan.FromMinutes(1)), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Outcome.Succeeded, result.Outcome.Message + "\n" + result.Netlist.Artifact.Text);
        return result.Dataset!.Plots[0];
    }

    [Fact]
    public async Task Stock_diodes_and_transistors_run()
    {
        var installation = await InstallationAsync();
        Part("melange-basic:voltage", "V1", ["vcc", "0"], ("value", "5"));
        Part("melange-basic:resistor", "R1", ["vcc", "d"], ("value", "1k"));
        Part("melange-basic:diode", "D1", ["d", "0"], ("model", "1N4148"));
        Part("melange-basic:resistor", "R2", ["vcc", "b"], ("value", "100k"));
        Part("ltspice:npn", "Q1", ["vcc", "b", "0"], ("value", "2N3904"));
        Part("melange-basic:resistor", "R3", ["vcc", "e"], ("value", "1k"));
        Part("ltspice:diode", "D2", ["e", "0"]);
        Part("ltspice:nmos", "M1", ["vcc", "d", "0"]);

        var plot = await RunAsync(installation, new OperatingPoint());

        Assert.InRange(plot.Find("V(d)")![0], 0.5, 0.8);
        Assert.InRange(plot.Find("V(b)")![0], 0.5, 0.8);
        Assert.InRange(plot.Find("V(e)")![0], 0.5, 0.9);
    }

    [Fact]
    public async Task An_op_amp_from_the_library_follows_its_input()
    {
        var installation = await InstallationAsync();
        Part("melange-basic:voltage", "V1", ["vcc", "0"], ("value", "15"));
        Part("melange-basic:voltage", "V2", ["vee", "0"], ("value", "-15"));
        Part("melange-basic:voltage", "V3", ["in", "0"], ("value", "2"));
        Part("ltspice:OpAmps/LT1001", "U1", ["in", "out", "vcc", "vee", "out"]);
        Part("ltspice:OpAmps/UniversalOpAmp2", "U2", ["in", "out2", "vcc", "vee", "out2"]);

        var plot = await RunAsync(installation, new OperatingPoint());

        Assert.Equal(2, plot.Find("V(out)")![0], 3);
        Assert.Equal(2, plot.Find("V(out2)")![0], 3);
    }

    [Fact]
    public async Task A_sample_and_hold_and_a_jumper_run()
    {
        var installation = await InstallationAsync();
        Part("melange-basic:voltage", "V1", ["in", "0"], ("value", "SINE(0 1 1k)"));
        Part("melange-basic:voltage", "V2", ["clock", "0"], ("value", "PULSE(0 1 0.25m 1u 1u 0.1m 1m)"));
        Part("ltspice:SpecialFunctions/sample", "A1", ["in", null, "clock", null, "held", "0"]);
        Part("ltspice:Misc/jumper", "J1", ["held", "out"]);
        Part("melange-basic:resistor", "R1", ["out", "0"], ("value", "1Meg")); // the output has 1k

        var plot = await RunAsync(installation, new Tran(new Time(1.2e-3), null, null, new Time(1e-6)));

        var held = plot.Find("V(out)")!;
        Assert.Equal(1, held[held.Length - 1], 1);
    }
}
