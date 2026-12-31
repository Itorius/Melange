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
}
