using Melange.Netlist;
using Melange.Results;
using Melange.Simulation;

namespace Melange.Simulators.Ngspice.Tests;

/// <summary>What the backend does without ngspice: reading results, taking measurements, and refusing what it must not run.</summary>
public sealed class NgspiceBackendTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-ngspice", Guid.NewGuid().ToString("N"));
    private readonly NgspiceBackend _backend = new();

    public NgspiceBackendTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Fixture(string name)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Melange.slnx")))
            {
                return Path.Combine(folder.FullName, "tests", "fixtures", "ngspice", name);
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }

    private Dataset Open(string name) => _backend.OpenResults(new ResultFiles(Fixture(name + ".cir"), null, [Fixture(name + ".raw")]));

    /// <summary>A raw file by a formula, with these measurements in its netlist.</summary>
    private Dataset Measure(string plot, IEnumerable<double> x, Func<double, double> y, params string[] measurements)
    {
        var points = x.ToList();
        var axis = plot.StartsWith("Noise", StringComparison.Ordinal) ? "frequency" : "time";
        var raw = Path.Combine(_folder, "m.raw");
        File.WriteAllText(raw, FormattableString.Invariant($"Title: t\nPlotname: {plot}\nFlags: real\nNo. Variables: 2\nNo. Points: {points.Count}\nVariables:\n\t0\t{axis}\t{axis}\n\t1\t{(axis == "time" ? "v(a)" : "onoise_spectrum")}\tvoltage\nValues:\n")
            + string.Concat(points.Select((p, i) => FormattableString.Invariant($"{i}\t{p:R}\n\t{y(p):R}\n\n"))));
        File.WriteAllLines(Path.Combine(_folder, "m.cir"), ["* t", .. measurements.Select(m => "* measured by Melange: .meas " + m)]);
        return _backend.OpenResults(new ResultFiles(Path.Combine(_folder, "m"), null, [raw]));
    }

    private static double? Value(Dataset data, string name) => Assert.Single(data.Measurements, m => m.Name == name).Value;

    [Fact]
    public void Measurements_of_a_transient_are_taken_from_its_results()
    {
        using var data = Open("tran");

        Assert.Equal(["v1ms", "trise", "never"], data.Measurements.Select(m => m.Name));
        Assert.Equal(1 - Math.Exp(-0.9995), Value(data, "v1ms")!.Value, 1e-3);
        Assert.Equal(1e-3 * Math.Log(0.9 / 0.5), Value(data, "trise")!.Value, 1e-6);
        Assert.True(data.Measurements[2].Failed);
        Assert.All(data.Measurements, m => Assert.Null(m.Step));
    }

    [Fact]
    public void Times_start_at_0_where_saving_starts_as_in_LTspice()
    {
        using (Measure("Transient Analysis", [4, 5, 7, 10], x => x, "TRAN early FIND V(a) AT=1", "TRAN late FIND V(a) AT=9"))
        {
        }

        var netlist = Path.Combine(_folder, "m.cir");
        File.AppendAllLines(netlist, [".tran 1 10 4"]);

        using var data = _backend.OpenResults(new ResultFiles(netlist, null, [Path.Combine(_folder, "m.raw")]));

        Assert.Equal([0, 1, 3, 6], data.Plots[0].Scale!.ToArray());
        Assert.Equal(1, data.Plots[0].Scale![1]);
        Assert.Equal(5, Value(data, "early"));
        Assert.Null(Value(data, "late"));
    }

    [Fact]
    public void Measurements_of_an_AC_analysis_are_in_dB_with_a_phase()
    {
        using var data = Open("ac");

        var corner = Assert.Single(data.Measurements);
        Assert.True(corner.IsComplex);
        Assert.Equal(-3.01, corner.Value!.Value, 0.1);
        Assert.Equal(-45, corner.Phase!.Value, 0.5);
        Assert.Equal(159.154943, corner.At);
    }

    [Fact]
    public void A_raw_file_opened_by_itself_has_what_its_netlist_says()
    {
        using var data = _backend.OpenResults(new ResultFiles(Fixture("op"), null, [Fixture("op.raw")]));
        Assert.Equal(7.5, Value(data, "vout")!.Value, 1e-9);

        using var sweep = _backend.OpenResults(new ResultFiles(Fixture("dc"), null, [Fixture("dc.raw")]));
        Assert.Equal("VCE", sweep.Plots[0].Scale!.Name);
    }

    [Fact]
    public void Statistics_are_over_the_axis_and_not_over_the_samples()
    {
        // A triangle from 0 to 2 and back, with most samples on its first half.
        double[] times = [0, 0.1, 0.2, 0.5, 1, 2];
        using var data = Measure("Transient Analysis", times, t => 2 - (2 * Math.Abs(1 - t)),
            "TRAN avg AVG V(a)", "TRAN rms RMS V(a)", "TRAN integ INTEG V(a)", "TRAN pp PP V(a) FROM=0.25", "TRAN part AVG V(a) FROM=0.25 TO=0.75",
            "TRAN min MIN V(a) FROM=1.5 TO=1.75", "TRAN max MAX V(a) TO=0.75", "TRAN out AVG V(a) FROM=5");

        Assert.Equal(1, Value(data, "avg")!.Value, 1e-12);
        Assert.Equal(2 / Math.Sqrt(3), Value(data, "rms")!.Value, 1e-12);
        Assert.Equal(2, Value(data, "integ")!.Value, 1e-12);
        Assert.Equal(2, Value(data, "pp")!.Value, 1e-12);
        Assert.Equal(1, Value(data, "part")!.Value, 1e-12);
        Assert.Equal(0.5, Value(data, "min")!.Value, 1e-12);
        Assert.Equal(1.5, Value(data, "max")!.Value, 1e-12);
        Assert.Null(Value(data, "out"));
    }

    [Fact]
    public void Crossings_are_counted_by_their_edge()
    {
        using var data = Measure("Transient Analysis", Enumerable.Range(0, 7).Select(i => (double)i), t => t % 2,
            "TRAN rise2 FIND V(a) WHEN V(a)=0.25 RISE=2", "TRAN fall1 FIND V(a) WHEN V(a)=0.25 FALL=1", "TRAN last FIND V(a) WHEN V(a)=0.25 CROSS=LAST",
            "TRAN width TRIG V(a) VAL=0.5 RISE=1 TARG V(a) VAL=0.5 FALL=1", "TRAN none FIND V(a) WHEN V(a)=0.25 RISE=4");

        Assert.Equal([2.25, 1.75, 5.75, null, null], data.Measurements.Select(m => m.At));
        Assert.Equal([0.25, 0.25, 0.25, 1, null], data.Measurements.Select(m => m.Value));
    }

    [Fact]
    public void The_integral_of_noise_is_its_total()
    {
        using var data = Measure("Noise Spectral Density Curves", [10, 100, 1010], _ => 2e-9, "NOISE total INTEG V(onoise)");

        Assert.Equal(2e-9 * Math.Sqrt(1000), Value(data, "total")!.Value, 1e-15);
    }

    [Theory]
    [InlineData("R1 a 0 1k\n", null)]
    [InlineData("* see .control\n.include x.lib\n", null)]
    [InlineData(" .CONTROL\nshell x\n.endc", ".control")]
    [InlineData("*#shell x", ".control")]
    [InlineData(".model p D_COSIM(simulation=\"x\")", "D_COSIM")]
    public void Text_that_starts_programs_is_recognised(string text, string? problem)
    {
        var found = NgspiceSafety.Problem(text);
        Assert.Equal(problem is null, found is null);
        Assert.Contains(problem ?? "", found ?? "", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_netlist_with_commands_is_not_run(bool isIncluded, bool isNested)
    {
        const string Commands = ".control\nshell x\n.endc\n";
        File.WriteAllText(Path.Combine(_folder, "bad.lib"), Commands);
        File.WriteAllText(Path.Combine(_folder, "outer.lib"), ".lib 'bad.lib'\n");
        var file = Path.Combine(_folder, isNested ? "outer.lib" : "bad.lib");
        var text = "* t\n" + (isIncluded || isNested ? $".include \"{file}\"\n" : Commands) + ".op\n.end\n";

        var completed = await RunAsync(new NetlistArtifact(text, ".cir", SourceMap.Empty, []));

        Assert.Equal(RunStatus.Failed, completed.Outcome.Status);
        Assert.Contains("Melange does not run it", completed.Outcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_program_that_is_not_there_ends_the_run_as_failed()
    {
        var completed = await RunAsync(new NetlistArtifact("* t\n.op\n.end\n", ".cir", SourceMap.Empty, []));

        Assert.Equal(RunStatus.Failed, completed.Outcome.Status);
        Assert.StartsWith("ngspice could not be started", completed.Outcome.Message, StringComparison.Ordinal);
        Assert.Contains("set filetype=binary", File.ReadAllText(Path.Combine(Path.GetDirectoryName(completed.Files.Netlist)!, ".spiceinit")), StringComparison.Ordinal);
    }

    private async Task<SimulationEvent.Completed> RunAsync(NetlistArtifact netlist)
    {
        var installation = new SimulatorInstallation(NgspiceBackend.SimulatorId, Path.Combine(_folder, "nowhere", "ngspice"), null, "test");
        var folder = RunFolder.Create(_folder, "test", NgspiceBackend.SimulatorId, DateTimeOffset.UtcNow);
        await using var run = _backend.CreateRun(new SimulationRequest(installation, netlist, folder, "test", new SimulationRunOptions()));
        var events = new List<SimulationEvent>();
        await foreach (var item in run.RunAsync(TestContext.Current.CancellationToken))
        {
            events.Add(item);
        }

        return Assert.IsType<SimulationEvent.Completed>(Assert.Single(events));
    }
}
