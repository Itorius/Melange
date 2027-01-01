using System.Text.Json;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Schematic;
using Melange.Schematic.Editing;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Melange.Mcp.Tests;

/// <summary>What the tools promise, seen from an MCP client.</summary>
public class ContractTests
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public async Task The_tools_and_their_schemas_are_the_ones_in_the_golden_file()
    {
        await using var agent = await Agent.StartAsync(project: null);
        var tools = await agent.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var text = JsonSerializer.Serialize(
            tools.Select(t => t.ProtocolTool).OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => new { t.Name, t.Title, t.Description, t.InputSchema, t.Annotations?.ReadOnlyHint, t.Annotations?.DestructiveHint }),
            Indented).ReplaceLineEndings("\n") + "\n";

        var golden = GoldenPath("tools.json");
        if (Environment.GetEnvironmentVariable("MELANGE_UPDATE_GOLDENS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
            await File.WriteAllTextAsync(golden, text, TestContext.Current.CancellationToken);
        }

        Assert.Equal((await File.ReadAllTextAsync(golden, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public async Task Every_tool_and_parameter_says_what_it_is_for()
    {
        await using var agent = await Agent.StartAsync(project: null);
        foreach (var tool in await agent.Client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken))
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), tool.Name);
            foreach (var parameter in tool.JsonSchema.GetProperty("properties").EnumerateObject())
            {
                Assert.True(parameter.Value.TryGetProperty("description", out _), $"{tool.Name}.{parameter.Name}");
            }
        }
    }

    [Fact]
    public async Task Without_a_project_the_tools_say_how_to_open_one()
    {
        await using var agent = await Agent.StartAsync(project: null);

        Assert.Contains("open_project", await agent.Fails("get_sheet"), StringComparison.Ordinal);
        Assert.Contains("open_project", await agent.Fails("place_component", new { part = "melange-basic:resistor" }), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("sub/../../outside.mproj")]
    [InlineData("/tmp/outside.mproj")]
    [InlineData("notes.txt")]
    [InlineData("")]
    public async Task Only_projects_in_the_folder_can_be_opened_or_made(string path)
    {
        await using var agent = await Agent.StartAsync(project: null);

        await agent.Fails("open_project", new { path });
        await agent.Fails("open_project", new { path, create = true });

        Assert.Empty(Directory.EnumerateFileSystemEntries(agent.Host.Folder));
        Assert.Null(agent.Host.Session);
    }

    [Fact]
    public async Task A_link_does_not_lead_out_of_the_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making links needs special rights on Windows.");
        await using var other = await Agent.StartAsync();
        await using var agent = await Agent.StartAsync(project: null);
        Directory.CreateSymbolicLink(Path.Combine(agent.Host.Folder, "link"), other.Host.Folder);

        Assert.Contains("link", await agent.Fails("open_project", new { path = "link/test.mproj" }), StringComparison.Ordinal);
        Assert.Contains("link", await agent.Fails("open_project", new { path = "link/new/new", create = true }), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".include /etc/passwd")]
    [InlineData(".lib secret.lib")]
    [InlineData(".wave out.wav 16 44100 V(out)")]
    [InlineData(".param a=1\n.inc x")]
    [InlineData("R9 out 0 1k")]
    [InlineData(".model x sw file = x")]
    [InlineData(".model x sw fi\n+le=x")]
    [InlineData("+ .param a=1")]
    [InlineData("")]
    public async Task Directives_that_reach_files_or_belong_elsewhere_are_refused(string text)
    {
        await using var agent = await Agent.StartAsync();

        await agent.Fails("add_directive", new { text });

        Assert.Null(agent.Session.UndoLabel);
    }

    [Theory]
    [InlineData(".subckt x a b\n.include /etc/passwd\n.ends")]
    [InlineData(".subckt x a b\n.control\nshell ls\n.endc\n.ends")]
    [InlineData(".model x sw fi\n+le=x")]
    [InlineData(".model x sw\n.tran 1m")]
    [InlineData(".model a d\n.model b d")]
    [InlineData(".subckt x a b")]
    [InlineData("")]
    public async Task Models_that_are_not_just_one_model_are_refused(string text)
    {
        await using var agent = await Agent.StartAsync();

        await agent.Fails("set_model", new { text });

        Assert.Null(agent.Session.UndoLabel);
    }

    [Fact]
    public async Task Parts_the_project_has_of_its_own_are_found_and_placed()
    {
        await using var agent = await Agent.StartAsync();
        const string Name = "models:a.lib/ZX81";
        var definition = new ComponentDefinition("models", "a.lib/ZX81", "D", [new("A", GridPoint.Origin), new("K", new GridPoint(0, 64))], [], "{name} {nodes} ZX81") { Description = "Diode", ModelText = () => ".model ZX81 D" };
        agent.Session.Execute(new KeepParts([new ProjectPart(ComponentRef.Parse(Name), PartFile.Write(Name, definition, null))]));

        var found = (await agent.Call("search_library", new { query = "zx81" })).GetProperty("parts")[0];
        await agent.Call("place_component", new { part = Name, x = 0, y = 0 });

        Assert.Equal(Name, found.GetProperty("part").GetString());
        Assert.Equal(2, found.GetProperty("pins").GetArrayLength());
        Assert.Equal(Name, (await agent.Call("get_project")).GetProperty("keptParts")[0].GetString());
        Assert.Equal(Name, Assert.Single(agent.Session.Schematic.Sheets[0].Components).Definition.ToString());
    }

    [Fact]
    public async Task Inductors_can_be_coupled()
    {
        await using var agent = await Agent.StartAsync();
        foreach (var name in new[] { "La", "Lb" })
        {
            await agent.Call("place_component", new { part = "melange-basic:inductor", designator = name, properties = new { value = "1m" } });
        }

        await agent.Call("place_component", new { part = "melange-basic:resistor", designator = "Rx" });
        await agent.Fails("couple_inductors", new { inductors = new[] { "La", "Rx" }, coefficient = "1" });
        await agent.Fails("couple_inductors", new { inductors = new[] { "La", "Lb" }, coefficient = "1.1" });
        await agent.Fails("couple_inductors", new { inductors = new[] { "La", "Lb" } });
        await agent.Call("couple_inductors", new { inductors = new[] { "La", "Lb" }, coefficient = "1" });
        await agent.Call("couple_inductors", new { inductors = new[] { "Lb", "La" }, coefficient = "0.98" });

        var coupling = Assert.Single((await agent.Call("get_sheet")).GetProperty("couplings").EnumerateArray().ToList());
        Assert.Equal("0.98", coupling.GetProperty("coefficient").GetString());
        Assert.Equal("La", coupling.GetProperty("inductors")[0].GetString());

        await agent.Call("couple_inductors", new { inductors = new[] { "La", "Lb" } });
        Assert.Empty(agent.Session.Schematic.Sheets[0].Couplings);
    }

    [Fact]
    public async Task Parameters_and_models_are_not_text_on_the_sheet()
    {
        await using var agent = await Agent.StartAsync();
        await agent.Call("set_parameter", new { name = "R", value = "1M", comment = "the load" });
        await agent.Call("set_parameter", new { name = "r", value = "2k" });
        await agent.Call("set_model", new { text = ".model DX D(IS=1f)" });
        var placed = await agent.Call("add_directive", new { text = ".param C=1M\n.model DX D(IS=2f)\n.ic V(out)=0" });
        await agent.Fails("set_parameter", new { name = "a b", value = "1" });
        await agent.Fails("set_parameter", new { name = "a", value = "1\n.include x" });
        await agent.Fails("set_parameter", new { name = "gone" });

        Assert.Equal(".ic V(out)=0", placed.GetProperty("text").GetString());
        var document = agent.Session.Schematic;
        Assert.Equal([new("R", "2k") { Comment = "the load" }, new("C", "1m")], document.Sheets[0].Parameters);
        Assert.Equal(".model DX D(IS=2f)", Assert.Single(document.Models).Text);
        Assert.Equal("2k", (await agent.Call("get_sheet")).GetProperty("parameters")[0].GetProperty("value").GetString());
        Assert.Equal("D", (await agent.Call("get_project")).GetProperty("models")[0].GetProperty("kind").GetString());

        await agent.Call("set_parameter", new { name = "R" });
        await agent.Call("delete_model", new { name = "dx" });
        await agent.Fails("delete_model", new { name = "dx" });
        Assert.Equal("C", Assert.Single(agent.Session.Schematic.Sheets[0].Parameters).Name);
        Assert.Empty(agent.Session.Schematic.Models);
    }

    [Fact]
    public async Task Values_cannot_name_files_or_add_lines()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();
        var before = agent.Session.Project;

        await agent.Fails("set_property", new { part = "V1", name = "value", value = "PWL file=/etc/passwd" });
        await agent.Fails("set_property", new { part = "V1", name = "value", value = "wavefile = x.wav" });
        await agent.Fails("set_property", new { part = "R1", name = "value", value = "1k\n.include x" });
        await agent.Fails("set_property", new { part = "R1", name = "nonsense", value = "1" });
        await agent.Fails("set_property", new { part = "R1", name = "designator", value = "R1\n.include x" });
        await agent.Fails("upsert_profile", new { name = "Bode", analysis = ".ac dec 50 1 1k\n.include x" });
        await agent.Fails("upsert_profile", new { name = "Bode", analysis = ".include x" });
        await agent.Fails("upsert_profile", new { name = "Bode", sweeps = new[] { ".step param R file=x.txt" } });
        await agent.Fails("upsert_profile", new { name = "Bode", options = new Dictionary<string, string> { ["reltol"] = "1 \n.include x" } });
        await agent.Fails("upsert_profile", new { name = "Bode", options = new Dictionary<string, string> { ["a\n.include x"] = "1" } });
        await agent.Fails("upsert_profile", new { name = "Bode", options = new Dictionary<string, string> { ["a=1 b"] = "1" } });

        Assert.Same(before, agent.Session.Project);
    }

    [Fact]
    public async Task Part_values_use_M_for_mega_and_the_netlist_says_so()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();

        await agent.Call("set_property", new { part = "R1", name = "value", value = "1M" });

        Assert.Contains(" 1meg", (await agent.Call("get_netlist")).GetProperty("netlist").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Placing_says_where_the_pins_are()
    {
        await using var agent = await Agent.StartAsync();
        foreach (var (orientation, dx, dy) in new[] { ("R0", 0, 64), ("R90", -64, 0), ("R180", 0, -64), ("R270", 64, 0) })
        {
            var placed = (await agent.Call("place_component", new { part = "melange-basic:resistor", x = 320, y = 320, orientation })).GetProperty("placed");
            var second = placed.GetProperty("pins")[1];
            Assert.Equal((320 + dx, 320 + dy), (second.GetProperty("x").GetInt32(), second.GetProperty("y").GetInt32()));
        }
    }

    [Fact]
    public async Task Parts_can_be_moved_renamed_and_deleted()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();
        var nets = (await agent.Call("get_connectivity")).ToString();

        await agent.Call("move_objects", new { objects = new[] { "C1" }, dx = 64, dy = 0 });
        Assert.Equal(nets, (await agent.Call("get_connectivity")).ToString());

        await agent.Call("set_property", new { part = "C1", name = "designator", value = "C7" });
        Assert.Contains("C7.1", (await agent.Call("get_connectivity", new { net = "out" })).ToString(), StringComparison.Ordinal);
        Assert.Contains("C1", await agent.Fails("delete_objects", new { objects = new[] { "C1" } }), StringComparison.Ordinal);

        await agent.Call("delete_objects", new { objects = new[] { "C7" } });
        Assert.DoesNotContain(agent.Session.Schematic.Sheets[0].Components, c => c.Designator == "C7");
    }

    [Fact]
    public async Task Signals_are_sampled_evaluated_and_summed_up()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();
        await agent.Call("run_simulation");
        string[] signals = ["V(out)"];

        var table = await agent.Call("sample_vectors", new { signals, points = 3, from = 1, to = 1e4 });
        Assert.Equal([1, 100, 1e4], table.GetProperty("rows").EnumerateArray().Select(r => Math.Round(r[0].GetDouble(), 6)));
        Assert.Equal(-1.44, table.GetProperty("rows")[1][1].GetDouble(), 0.01);
        Assert.Equal(-32.1, table.GetProperty("rows")[1][2].GetDouble(), 0.1);

        var stats = (await agent.Call("get_vector_stats", new { signals })).GetProperty("signals");
        Assert.Equal(2, stats.GetArrayLength());
        Assert.Equal(0, stats[0].GetProperty("max").GetDouble(), 0.001);
        Assert.False(stats[0].TryGetProperty("average", out _));

        var value = await agent.Call("evaluate_expression", new { expression = "V(out)*2", at = new[] { 1.0 } });
        Assert.Equal(6.02, value.GetProperty("values")[0].GetProperty("values")[0].GetProperty("value").GetDouble(), 0.01);

        var crossing = await agent.Call("measure", new { what = "crossings", signal = "V(out)", level = -20 });
        Assert.Equal(1583.6, crossing.GetProperty("results")[0].GetProperty("crossings")[0].GetProperty("at").GetDouble(), 5.0);

        Assert.Contains("list_vectors", await agent.Fails("evaluate_expression", new { expression = "V(nowhere)" }), StringComparison.Ordinal);
        Assert.Contains("There are no values", await agent.Fails("sample_vectors", new { signals, from = 1e12 }), StringComparison.Ordinal);
        await agent.Fails("measure", new { what = "noise" });
        await agent.Fails("measure", new { what = "guess" });
        await agent.Fails("list_vectors", new { run = "../../x" });
    }

    /// <summary>A clock that is high from 0.5 ms to 1 ms, and then unknown from 1.25 ms on, between the points at 0, 1 and 2 ms.</summary>
    [Fact]
    public async Task Digital_signals_are_listed_and_measured_at_their_changes()
    {
        var wave = new LogicWave.Builder();
        wave.Add(0, LogicState.Low);
        wave.Add(0.5e-3, LogicState.High);
        wave.Add(1e-3, LogicState.Low);
        wave.Add(1.25e-3, LogicState.Unknown);
        var plot = new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage([0, 1e-3, 2e-3])), [], [new StepRange(0, 0, 3, new Dictionary<string, double>())], false)
        {
            Digital = [new DigitalSignal("clk", 5, [wave.Build()])],
        };
        await using var agent = await Agent.StartAsync(new FakeBackend { ReadsResults = true, Results = _ => plot });
        await agent.BuildRcAsync();
        await agent.Call("upsert_profile", new { name = "Bode", analysis = ".tran 2m" });
        await agent.Call("run_simulation");

        Assert.Contains("D(clk)", (await agent.Call("list_vectors")).GetRawText(), StringComparison.Ordinal);

        var changes = (await agent.Call("measure", new { what = "changes", signal = "D(clk)" })).GetProperty("results")[0];
        Assert.Equal(3, changes.GetProperty("count").GetInt32());
        Assert.Equal([(0, "0"), (0.5e-3, "1"), (1e-3, "0"), (1.25e-3, "x")], changes.GetProperty("changes").EnumerateArray().Select(c => (c.GetProperty("at").GetDouble(), c.GetProperty("state").GetString()!)));

        var crossings = (await agent.Call("measure", new { what = "crossings", signal = "D(clk)" })).GetProperty("results")[0].GetProperty("crossings");
        Assert.Equal([(0.5e-3, "rise"), (1e-3, "fall")], crossings.EnumerateArray().Select(c => (c.GetProperty("at").GetDouble(), c.GetProperty("edge").GetString()!)));

        var stats = (await agent.Call("get_vector_stats", new { signals = new[] { "D(clk)" } })).GetProperty("signals")[0];
        Assert.Equal(0.4, stats.GetProperty("average").GetDouble(), 1e-9);
        Assert.Contains("not a digital signal", await agent.Fails("measure", new { what = "changes", signal = "time" }), StringComparison.Ordinal);

        // A picture of digital signals alone has lanes and no axis for a unit.
        var picture = Agent.Text(await agent.Raw("render_plot", new { signals = new[] { "D(clk)", "bin(D(clk), logic(time, 1m))" }, format = "svg" }));
        Assert.Contains("D(clk)", picture, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transient_run_has_averages_and_an_envelope()
    {
        await using var agent = await Agent.StartAsync(new FakeBackend { ReadsResults = true });
        await agent.BuildRcAsync();
        await agent.Call("upsert_profile", new { name = "Bode", analysis = ".tran 2m" });
        await agent.Call("run_simulation");

        var stats = (await agent.Call("get_vector_stats", new { signals = new[] { "V(out)" } })).GetProperty("signals")[0];
        Assert.Equal(0.4375, stats.GetProperty("average").GetDouble(), 1e-9);
        Assert.Equal(0.75, stats.GetProperty("last").GetDouble());

        var envelope = await agent.Call("sample_vectors", new { signals = new[] { "V(out)" }, points = 2, envelope = true });
        Assert.Equal([0, 0, 0.5], envelope.GetProperty("rows")[0].EnumerateArray().Select(v => v.GetDouble()));
    }

    [Fact]
    public async Task A_long_run_goes_on_and_can_be_stopped()
    {
        await using var agent = await Agent.StartAsync(new FakeBackend { Hang = true });
        await agent.BuildRcAsync();

        Assert.Equal("running", (await agent.Call("run_simulation", new { waitSeconds = 0.05 })).GetProperty("status").GetString());
        await agent.Fails("run_simulation");
        Assert.Equal("running", (await agent.Call("get_run_status")).GetProperty("status").GetString());
        await agent.Call("cancel_run");
        Assert.Equal("cancelled", (await agent.Call("get_run_status", new { waitSeconds = 20 })).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_simulator_error_names_the_part_it_is_about()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();
        var lines = (await agent.Call("get_netlist")).GetProperty("netlist").GetString()!.Split('\n');
        var line = Array.FindIndex(lines, l => l.StartsWith("R1 ", StringComparison.Ordinal)) + 1;
        await agent.Call("save_project");

        await using var failing = await Agent.StartAsync(new FakeBackend { ErrorLine = line }, agent.Host.Folder, project: null);
        await failing.Call("open_project", new { path = "test" });
        var run = await failing.Call("run_simulation");

        Assert.Equal("failed", run.GetProperty("status").GetString());
        Assert.Contains("R1", run.GetProperty("problems")[0].GetProperty("objects").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resources_show_the_project_a_sheet_and_a_log()
    {
        await using var agent = await Agent.StartAsync();
        await agent.BuildRcAsync();

        async Task<string> Read(string uri) => Assert.IsType<TextResourceContents>(Assert.Single((await agent.Client.ReadResourceAsync(uri, cancellationToken: TestContext.Current.CancellationToken)).Contents)).Text;

        Assert.Contains("\"Bode\"", await Read("melange://project"), StringComparison.Ordinal);
        Assert.Contains("\"C1\"", await Read("melange://sheets/Main"), StringComparison.Ordinal);
        await Assert.ThrowsAnyAsync<McpException>(() => Read("melange://runs/none/log"));
    }

    private static string GoldenPath(string name)
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Melange.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return Path.Combine(folder, "tests", "Melange.Mcp.Tests", "golden", name);
    }

    [Fact]
    public async Task The_simulator_of_the_project_can_be_picked_by_its_id()
    {
        await using var agent = await Agent.StartAsync();
        var id = (await agent.Call("list_simulators")).GetProperty("simulators")[0].GetProperty("id").GetString();

        Assert.Equal(id, (await agent.Call("set_simulator", new { simulator = id })).GetProperty("simulator").GetString());
        await agent.Fails("set_simulator", new { simulator = "none-such" });
    }
}
