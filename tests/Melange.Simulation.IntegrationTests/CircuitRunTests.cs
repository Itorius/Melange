using Melange.Analysis;
using Melange.Application;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.IO;
using Melange.Library.Basic;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Results;
using Melange.Schematic;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Puts circuits together from nets by name, and runs them in an installed simulator.</summary>
public abstract class CircuitRunTests(ISimulatorBackend backend) : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-blocks", Guid.NewGuid().ToString("N"));
    private List<SheetObject> _objects = [];
    private readonly List<(Sheet Sheet, string[] Ports)> _blocks = [];
    private Dataset? _data;
    private int _x;

    public void Dispose()
    {
        _data?.Dispose();
        for (var tries = 1; Directory.Exists(_folder); tries++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (Exception e) when (tries < 40 && e is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50);
            }
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A part with a net at each pin, in the order of its pins; "0" is ground, and an empty name leaves the pin unconnected.</summary>
    protected void Part(string kind, string name, string[] nets, params (string, string)[] properties)
    {
        _x += 320;
        var part = New(ComponentRef.Parse("melange-basic:" + kind), name, _x, 0, properties);
        _objects.Add(part);
        var taps = 0;
        foreach (var (pin, net) in BasicLibrary.Find(kind)!.For(part.Properties)!.Pins.Zip(nets).Where(p => p.Second.Length > 0))
        {
            if (pin.Bus is not { } bus)
            {
                Net(net, _x + pin.Position.X, pin.Position.Y);
                continue;
            }

            // A pin that is a bus has a tap for each of its nets.
            var end = new GridPoint(_x + pin.Position.X, 64 * ++taps);
            _objects.Add(new BusTap(ObjectId.NewId(), end with { Y = 0 }, end, bus.Name.Numbers.ElementAt(bus.Place).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Net(net, end.X, end.Y);
        }
    }

    private static ComponentInstance New(ComponentRef kind, string name, int x, int y, params (string, string)[] properties) =>
        new(ObjectId.NewId(), kind, name, new(x, y)) { Properties = PropertyBag.Create(properties) };

    private void Net(string net, int x, int y) =>
        _objects.Add(net == "0" ? New(ComponentRef.Parse("melange-basic:ground"), $"G{_objects.Count}", x, y) : new NetLabel(ObjectId.NewId(), new(x, y), net));

    protected void Directive(string text) => _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), text));

    /// <summary>A sheet to use as a block.</summary>
    protected void Block(string name, (string Name, PortDirection Direction)[] ports, Action draw)
    {
        var outer = _objects;
        _objects = [.. ports.Select((p, i) => new Port(ObjectId.NewId(), new(0, 1000 + (100 * i)), p.Name, p.Direction))];
        draw();
        _blocks.Add((new Sheet(ObjectId.NewId(), name).With(_objects), [.. ports.Select(p => p.Name)]));
        _objects = outer;
    }

    /// <summary>A block with a net at each of its ports, in their order.</summary>
    protected void Use(string block, string name, string[] nets, params (string, string)[] properties)
    {
        _x += 320;
        var (sheet, ports) = _blocks.Single(b => b.Sheet.Name == block);
        _objects.Add(New(ComponentRef.ForSheet(sheet.Id), name, _x, 2000, properties));
        var pins = Melange.Schematic.Hierarchy.BlockPins.Of(sheet);
        foreach (var (port, net) in ports.Zip(nets))
        {
            var pin = pins.Single(p => p.Name == port);
            Net(net, _x + pin.Position.X, 2000 + pin.Position.Y);
        }
    }

    protected async Task<Plot> RunAsync(SimulationAnalysis analysis, params ParameterSweep[] sweeps)
    {
        var result = await RunAsync(new SimulationProfile("p", analysis) { Sweeps = [.. sweeps] });
        Assert.True(result.Outcome.Succeeded, $"{result.Outcome.Message}\n{result.Netlist.Artifact.Text}");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is not (NetlistCodes.UnconnectedPin or NetlistCodes.RenamedNode));
        var plot = _data!.Plots[0];

        // Only the user's signals: none of what stands for a block, and no current of one.
        Assert.DoesNotContain(plot.Vectors, v => v.Name.Contains("melange", StringComparison.OrdinalIgnoreCase) || v.Name.StartsWith("I(A", StringComparison.OrdinalIgnoreCase));
        return plot;
    }

    /// <summary>Runs the circuit with a profile, however that ends.</summary>
    protected async Task<RunResult> RunAsync(SimulationProfile profile)
    {
        var installation = (await backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, $"{backend.DisplayName} is not installed.");
        var schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(_objects));
        schematic = _blocks.Aggregate(schematic, (s, b) => s.AddSheet(b.Sheet));
        var session = DocumentSession.New(new Project("test") { Schematic = schematic, Profiles = [profile] });
        session.Save(Path.Combine(_folder, "test.mproj"));
        var result = await new SimulationService(new NetlistService(LibraryCatalog.CreateBasic()))
            .RunAsync(session, profile.Name, backend, installation!, new SimulationRunOptions(TimeSpan.FromMinutes(1)), cancellationToken: TestContext.Current.CancellationToken);
        _data?.Dispose();
        _data = result.Dataset;
        return result;
    }

    protected static double Near(Plot plot, string signal, double x)
    {
        var scale = plot.Scale!;
        var i = Enumerable.Range(1, plot.PointCount - 1).First(p => scale[p] >= x || p == plot.PointCount - 1);
        var v = plot.Find(signal) ?? plot.Find(signal.Replace('[', '_').Replace(']', '_'))!; // ngspice has no brackets in the names of nets
        return v[i - 1] + ((v[i] - v[i - 1]) * (x - scale[i - 1]) / (scale[i] - scale[i - 1]));
    }
}
