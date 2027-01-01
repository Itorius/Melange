using Melange.Analysis;
using Melange.Application;
using Melange.Application.Models;
using Melange.Core;
using Melange.IO;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>SPICE parts made in the part editor, in the installed simulators. Skipped where one is not installed.</summary>
public sealed class MadePartsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("melange-made-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    [Trait("Requires", "ngspice")]
    public Task A_subcircuit_and_a_device_run_in_ngspice() => Runs(new NgspiceBackend());

    [Fact]
    [Trait("Requires", "ltspice")]
    public Task A_subcircuit_and_a_device_run_in_LTspice() => Runs(new LTspiceBackend());

    private async Task Runs(ISimulatorBackend backend)
    {
        var token = TestContext.Current.CancellationToken;
        var installation = (await backend.DetectAsync(token)).FirstOrDefault();
        Assert.SkipWhen(installation is null, $"{backend.DisplayName} is not installed.");

        // A divider whose lower end is not ground, with its pins at other places than those of the text, and a diode the wrong way round.
        var document = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main"));
        document = Save(document, PartDraft.Spice(".subckt Divider IN OUT COM R=1k\nR1 IN OUT {R}\nR2 OUT COM 1k\n.ends") with
        {
            Shape = PartShape.Box,
            Pins = [new("COM", "COM", PinSide.Bottom), new("OUT", "Middle", PinSide.Right), new("IN", "IN", PinSide.Top)],
        }, "My divider");
        document = Save(document, PartDraft.Spice(".model Mine D(IS=1n)"), "Mine");
        Place("melange-basic:voltage", "V1", ["in", "0"], ("value", "4"));
        Place("melange-basic:voltage", "V2", ["low", "0"], ("value", "1"));
        Place("project:My divider", "X1", ["in", "out", "low"], ("R", "2k"));
        Place("melange-basic:voltage", "V3", ["up", "0"], ("value", "1"));
        Place("melange-basic:resistor", "R1", ["up", "cathode"], ("value", "1k"));
        Place("project:Mine", "D1", ["0", "cathode"]);

        var session = DocumentSession.New(new Project("made") { Schematic = document, Profiles = [new SimulationProfile("Run", new OperatingPoint())] });
        session.Save(Path.Combine(_folder, "made.mproj"));
        var result = await new SimulationService(new NetlistService(LibraryCatalog.CreateBasic())).RunAsync(session, "Run", backend, installation!, new SimulationRunOptions(TimeSpan.FromMinutes(1)), cancellationToken: token);

        Assert.True(result.Outcome.Succeeded, $"{result.Outcome.Message}\n{string.Join('\n', result.Diagnostics)}\n{result.Netlist.Artifact.Text}");
        using var data = result.Dataset!;
        Assert.Equal(2, data.Plots[0].Find("V(out)")![0], 1e-6);
        Assert.Equal(1, data.Plots[0].Find("V(cathode)")![0], 1e-4);

        static SchematicDocument Save(SchematicDocument to, PartDraft draft, string name)
        {
            var build = draft.Build(new ComponentRef(PartDraft.SourceId, name));
            Assert.Empty(build.Problems);
            return new SavePart(new ProjectPart(new(PartDraft.SourceId, name), PartFile.Write(build.Part!.Reference, build.Part.Definition, build.Part.Symbol))).Apply(to);
        }

        void Place(string reference, string name, string[] nets, params (string, string)[] properties)
        {
            var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse(reference), name, new(document.Sheets[0].Components.Count() * 1000, 0)) { Properties = PropertyBag.Create(properties) };
            var pins = new BlockCatalog(LibraryCatalog.CreateBasic(), document).Find(reference)!.Pins;
            document = document.UpdateSheet(document.Sheets[0].Id, s => s.With([part, .. pins.Zip(nets).Select(p => new NetLabel(ObjectId.NewId(), part.Position + p.First.Position, p.Second))]));
        }
    }
}
