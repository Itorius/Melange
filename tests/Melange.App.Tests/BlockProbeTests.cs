using Melange.Analysis;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Schematic;

namespace Melange.App.Tests;

/// <summary>Results and errors inside blocks (M7, #133).</summary>
public sealed class BlockProbeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed record Project(DocumentSession Session, ComponentInstance First, ComponentInstance Second, NetLabel Mid, Port In, ComponentInstance R1);

    /// <summary>
    /// Main has V1 on net "a", into the block X1, whose output "out" goes into the block "2nd". Both are the sheet Filter:
    /// R1 from port in to net "mid", R2 from there to port out.
    /// </summary>
    private Project Create()
    {
        static ComponentInstance Part(string kind, string designator, int x, int y, string value = "1k") =>
            new(ObjectId.NewId(), ComponentRef.Parse($"melange-basic:{kind}"), designator, new GridPoint(x, y)) { Properties = PropertyBag.Create([("value", value)]) };
        static NetLabel Label(string name, int x, int y) => new(ObjectId.NewId(), new GridPoint(x, y), name);

        var r1 = Part("resistor", "R1", 0, 0);
        var mid = Label("mid", 0, 64);
        var input = new Port(ObjectId.NewId(), new GridPoint(0, 0), "in", PortDirection.Input);
        var filter = new Sheet(ObjectId.NewId(), "Filter").With(
            [r1, mid, input, Part("resistor", "R2", 0, 64), new Port(ObjectId.NewId(), new GridPoint(0, 128), "out", PortDirection.Output)]);
        var first = new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(filter.Id), "X1", new GridPoint(100, 0));
        var second = new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(filter.Id), "2nd", new GridPoint(400, 0));
        var main = new Sheet(ObjectId.NewId(), "Main").With(
        [
            Part("voltage", "V1", 0, 0, "1"), new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:ground"), "G1", new GridPoint(0, 64)),
            Label("a", 0, 0), first, Label("a", 100, 0), Label("out", 260, 0), second, Label("out", 400, 0), Label("end", 560, 0),
            Part("resistor", "Rload", 560, 0), new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:ground"), "G2", new GridPoint(560, 64)),
        ]);
        var session = DocumentSession.New(new IO.Project("blocks")
        {
            Schematic = SchematicDocument.Empty.AddSheet(main).AddSheet(filter),
            Profiles = [new SimulationProfile("Transient", new Tran(new Time(5e-3)))],
        });
        session.Save(Path.Combine(_folder, "blocks.mproj"));
        return new Project(session, first, second, mid, input, r1);
    }

    private async Task<(MainWindow Window, Project Project)> OpenAsync(FakeBackend backend)
    {
        var window = new MainWindow { Width = 1400, Height = 800 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        var project = Create();
        Assert.Null(await window.OpenProjectAsync(project.Session.Path!));
        await window.Run.RunCommand.ExecuteAsync(null);
        window.Settle();
        return (window, project);
    }

    private static string[] Legend(MainWindow window) => [.. window.RunResults.SelectedPlot!.Legend.Select(v => v.DisplayName)];

    [Fact]
    public Task Probing_one_net_through_two_blocks_gives_two_traces() => Headless.RunAsync(async () =>
    {
        // Names as LTspice writes them: the blocks in lower case, the part as it is.
        var (window, project) = await OpenAsync(new FakeBackend { MoreVectors = ["V(a)", "V(x1:mid)", "V(x2nd:mid)", "I(x2nd:R1)", "Ix(x1:in)", "Ix(x2nd:in)"] });
        var editor = window.Editor;
        var results = window.RunResults;
        Assert.Empty(editor.RunDiagnostics);
        foreach (var vector in results.SelectedPlot!.Legend.ToList())
        {
            vector.IsPlotted = false;
        }

        Assert.True(editor.OpenBlock(project.First.Id));
        editor.Probe(project.Mid.Id);
        editor.GoUp();
        editor.OpenBlock(project.Second.Id);
        editor.Probe(project.Mid.Id);
        editor.Probe(project.R1.Id);
        Assert.Null(editor.Error);
        Assert.Equal(["V(X1:mid)", "V(2nd:mid)", "I(2nd:R1)"], Legend(window));

        // The net at the port is the one outside: "out" for the second block, "a" for the first.
        editor.Probe(project.In.Id);
        editor.GoUp();
        editor.OpenBlock(project.First.Id);
        editor.Probe(project.In.Id);
        Assert.Equal(["V(a)", "V(out)"], Legend(window).Where(n => !n.Contains(':', StringComparison.Ordinal)).Order(StringComparer.Ordinal));

        // On the block itself, the current into its first pin.
        editor.GoUp();
        editor.Probe(project.Second.Id);
        Assert.Contains("Ix(2nd:in)", Legend(window));

        // A trace lights its net where it is, and its block from outside.
        Assert.Equal([project.Second.Id], results.ObjectsOf("V(x2nd:mid)"));
        Assert.Equal([project.Second.Id], results.ObjectsOf("I(x2nd:R1)"));
        editor.OpenBlock(project.Second.Id);
        Assert.Equal([project.Mid.Id], results.ObjectsOf("V(x2nd:mid)"));
        Assert.Equal([project.R1.Id], results.ObjectsOf("I(x2nd:R1)"));
        Assert.Null(results.ObjectsOf("V(x1:mid)"));
        Assert.Contains(project.In.Id, results.ObjectsOf("V(out)")!);
        window.Close();
    });

    [Fact]
    public Task An_error_inside_a_block_leads_to_the_part_there() => Headless.RunAsync(async () =>
    {
        // Title, Rload, V1, X1, X2nd, .subckt, R1.
        var backend = new FakeBackend { ErrorLine = 7 };
        var (window, project) = await OpenAsync(backend);
        Assert.StartsWith("R1 ", backend.LastRequest!.Netlist.Text.Split('\n')[6], StringComparison.Ordinal);

        var problem = Assert.Single(window.Problems.Items, i => i.Code == "fake.error");
        Assert.Equal([project.R1.Id], problem.Objects);
        window.Problems.Show(problem);

        Assert.Equal("Filter", window.Editor.Sheet!.Name);
        Assert.Equal("Main / X1", window.Editor.PathText);
        Assert.Equal([project.R1.Id], window.Editor.Selection);
        window.Close();
    });
}
