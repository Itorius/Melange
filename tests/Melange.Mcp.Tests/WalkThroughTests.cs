using Melange.Application;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Results;
using ModelContextProtocol.Protocol;

namespace Melange.Mcp.Tests;

/// <summary>What the milestone asks for: an agent builds an RC filter, runs it and reports the -3 dB point.</summary>
public class WalkThroughTests
{
    [Fact]
    public async Task An_agent_builds_an_RC_filter_runs_it_and_finds_its_cutoff()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();

        var check = await agent.Call("run_erc");
        Assert.True(check.GetProperty("ok").GetBoolean(), check.ToString());
        Assert.Equal(0, check.GetProperty("problems").GetArrayLength());

        var netlist = (await agent.Call("get_netlist")).GetProperty("netlist").GetString()!;
        Assert.Contains("C1 out 0 1u", netlist, StringComparison.Ordinal);

        var run = await agent.Call("run_simulation");
        Assert.Equal("succeeded", run.GetProperty("status").GetString());
        Assert.Equal("V(out)", run.GetProperty("results").GetProperty("plots")[0].GetProperty("vectors")[0].GetString());

        var measured = await agent.Call("measure", new { what = "frequency_response", signal = "V(out)" });
        Assert.Equal(159.15, measured.GetProperty("results")[0].GetProperty("upperCutoffHz").GetDouble(), 0.5);
    }

    [Fact]
    public async Task Every_change_is_one_undo_step_that_says_an_agent_made_it()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();
        var labels = new List<string>();

        while (agent.Session.UndoLabel is { } label)
        {
            labels.Insert(0, label);
            agent.Session.Undo();
        }

        Assert.Equal(
            [
                "Agent: place V1", "Agent: place R1", "Agent: place C1", "Agent: place GND1",
                "Agent: connect V1.+ to R1.1", "Agent: connect R1.2 to C1.1", "Agent: connect V1.- to GND1.0 to C1.2",
                "Agent: label C1.1 out", "Agent: add profile Bode",
            ], labels);
        Assert.Empty(agent.Session.Schematic.Sheets[0].Objects);
        Assert.Empty(agent.Session.Profiles);
    }

    [Theory]
    [InlineData("render_sheet")]
    [InlineData("render_plot")]
    public async Task Pictures_come_as_png_and_svg(string tool)
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();
        await agent.Call("run_simulation");
        string[] signals = ["V(out)"];

        var png = await agent.Raw(tool, tool == "render_plot" ? new { signals } : new { });
        var svg = await agent.Raw(tool, tool == "render_plot" ? new { signals, format = "svg" } : new { format = "svg" });

        Assert.False(png.IsError is true, Agent.Text(png));
        var image = Assert.IsType<ImageContentBlock>(Assert.Single(png.Content));
        Assert.Equal("image/png", image.MimeType);
        var bytes = image.DecodedData.ToArray();
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], bytes[..4]);
        Assert.Contains("<svg", Agent.Text(svg), StringComparison.Ordinal);
        if (Environment.GetEnvironmentVariable("MELANGE_SCREENSHOTS") is { Length: > 0 } folder)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, tool + ".png"), bytes, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task An_ac_signal_is_drawn_as_a_nyquist_plot()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();
        await agent.Call("run_simulation");
        string[] signals = ["V(out)"];

        var svg = await agent.Raw("render_plot", new { signals, format = "svg", nyquist = true });
        Assert.False(svg.IsError is true, Agent.Text(svg));
        Assert.Contains("negative", Agent.Text(svg), StringComparison.Ordinal);

        string[] real = ["mag(V(out))"];
        Assert.Contains("not complex", await agent.Fails("render_plot", new { signals = real, nyquist = true }), StringComparison.Ordinal);
        Assert.Contains("no points", await agent.Fails("render_plot", new { signals, nyquist = true, from = 1e15 }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task S_parameters_are_drawn_as_a_Smith_chart()
    {
        static ResultVector Vector(string name, string unit, params double[] values) => new(name, VectorKind.Other, new Complexes(values), unit);
        var result = new Plot("SP Analysis", AnalysisKind.SParameters, new ResultVector("frequency", VectorKind.Frequency, new Complexes([1e6, 2e6, 3e6])),
            [Vector("S11", "", 0.1, 0.2, 0.3), Vector("Z11", "Ω", 50, 60, 70)], [new StepRange(0, 0, 3, new Dictionary<string, double>())], isComplex: true);
        await using var agent = await Agent.StartAsync(new FakeBackend { ReadsResults = true, Results = _ => result });
        await agent.BuildRcAsync();
        await agent.Call("run_simulation");

        string[] reflection = ["S11"];
        var svg = Agent.Text(await agent.Raw("render_plot", new { signals = reflection, format = "svg", nyquist = true }));
        Assert.Contains("Smith chart", svg, StringComparison.Ordinal);
        Assert.Contains("impedance as a multiple", svg, StringComparison.Ordinal);
        string[] impedance = ["Z11"];
        Assert.Contains("reflections", await agent.Fails("render_plot", new { signals = impedance, nyquist = true }), StringComparison.Ordinal);
    }

    private sealed class Complexes(double[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => true;

        public double GetReal(int index) => values[index];

        public System.Numerics.Complex GetComplex(int index) => values[index];
    }

    [Fact]
    public async Task What_was_built_is_there_after_saving_and_opening_again()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();
        Assert.Contains("not saved", await agent.Fails("open_project", new { path = "other/other", create = true }), StringComparison.Ordinal);

        await agent.Call("save_project");
        Assert.Contains("other/other.mproj", await agent.Fails("open_project", new { path = "other", create = true }), StringComparison.Ordinal);
        await agent.Call("open_project", new { path = "other/other", create = true });
        var project = await agent.Call("open_project", new { path = "test.mproj" });

        Assert.False(project.GetProperty("unsavedChanges").GetBoolean());
        Assert.Equal(4, project.GetProperty("sheets")[0].GetProperty("parts").GetInt32());
        Assert.Equal("Bode", project.GetProperty("profiles")[0].GetString());
    }

    [Fact]
    public async Task A_pin_that_is_a_bus_is_one_pin()
    {
        await using var agent = await Agent.StartAsync();
        var inner = new Sheet(ObjectId.NewId(), "Inner");
        SheetObject[] ports = [new Port(ObjectId.NewId(), GridPoint.Origin, "in[1:0]", PortDirection.Input), new Port(ObjectId.NewId(), new GridPoint(0, 64), "en", PortDirection.Input)];
        var main = agent.Session.Schematic.Sheets[0].Id;
        ComponentInstance Block(string name, int y) => new(ObjectId.NewId(), ComponentRef.ForSheet(inner.Id), name, new GridPoint(0, y));
        agent.Session.Execute(new SchematicChange(new CompositeEdit("Add sheet", [new AddSheet(inner), new AddObjects(inner.Id, [.. ports])])));
        agent.Session.Execute(new SchematicChange(new AddObjects(main, [Block("X1", 0), Block("X2", 320)])));

        Assert.Contains("one has 2 nets and the other 1 net", await agent.Fails("connect_pins", new { pins = new[] { "X1.in[1:0]", "X2.en" } }), StringComparison.Ordinal);
        await agent.Call("connect_pins", new { pins = new[] { "X1.in[1:0]", "X2.in[1:0]" } });
        await agent.Call("add_net_label", new { pin = "X1.in[1:0]", name = "D[1:0]" });

        var pin = (await agent.Call("get_sheet", new { sheet = "Main" })).GetProperty("parts").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "X2").GetProperty("pins")[0];
        Assert.Equal("in[1:0]", pin.GetProperty("name").GetString());
        Assert.Equal(["D[1]", "D[0]"], pin.GetProperty("nets").EnumerateArray().Select(n => n.GetString()));
    }
    [Fact]
    public async Task The_bus_of_an_adc_is_one_pin_as_wide_as_its_bits()
    {
        await using var agent = await Agent.StartAsync();
        var main = agent.Session.Schematic.Sheets[0].Id;
        ComponentInstance Part(string kind, int x) => new(ObjectId.NewId(), ComponentRef.Parse("melange-basic:" + kind), "A" + x, new GridPoint(x, 0)) { Properties = PropertyBag.Create([("bits", "4")]) };
        agent.Session.Execute(new SchematicChange(new AddObjects(main, [Part("adc", 0), Part("dac", 320)])));

        await agent.Call("connect_pins", new { pins = new[] { "A0.D[3:0]", "A320.D[3:0]" } });
        await agent.Call("add_net_label", new { pin = "A0.D[3:0]", name = "n[3:0]" });

        var pin = (await agent.Call("get_sheet", new { sheet = "Main" })).GetProperty("parts").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "A320").GetProperty("pins")[0];
        Assert.Equal("D[3:0]", pin.GetProperty("name").GetString());
        Assert.Equal(["n[3]", "n[2]", "n[1]", "n[0]"], pin.GetProperty("nets").EnumerateArray().Select(n => n.GetString()));
    }
}
