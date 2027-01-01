using Melange.Simulators.Ngspice;

namespace Melange.Cli.Tests;

[Trait("Requires", "ngspice")]
public sealed class NgspiceEndToEndTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_RF_filter_runs_and_its_S_parameters_become_a_Touchstone_file()
    {
        var installed = await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken);
        Assert.SkipWhen(installed.Count == 0, "ngspice is not installed.");
        var folder = Repo.CopySample("rf-filter");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await CliApp.RunAsync(["run", folder, "--profile", "Against the inductor"], output, error, TestContext.Current.CancellationToken);
        Assert.True(exit == CliApp.Success, $"{output}\n{error}");
        var raw = Directory.GetFiles(Path.Combine(folder, ".melange", "runs"), "*.raw", SearchOption.AllDirectories).Single();

        Assert.Equal(CliApp.Success, await CliApp.RunAsync(["touchstone", raw, "--step", "2"], output, error, TestContext.Current.CancellationToken));
        var file = Path.ChangeExtension(raw, ".s2p");
        var lines = await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken);
        Assert.Equal("# HZ S RI R 50", lines[2]);
        Assert.Equal(3 + 301, lines.Length);

        // The optimizer moves the cutoff from 100 to 150 MHz and keeps the match.
        using var optimized = new StringWriter();
        exit = await CliApp.RunAsync(["optimize", folder, "--profile", "S-parameters"], optimized, error, TestContext.Current.CancellationToken);
        Assert.True(exit == CliApp.Success, $"{optimized}\n{error}");
        Assert.Contains("Upper cutoff of S21", optimized.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, optimized.ToString().Split(", reached)").Length - 1);

        // Not over a file that is there, and no step that is not.
        Assert.Equal(CliApp.Failure, await CliApp.RunAsync(["touchstone", raw], output, error, TestContext.Current.CancellationToken));
        Assert.Equal(CliApp.Success, await CliApp.RunAsync(["touchstone", raw, "--overwrite"], output, error, TestContext.Current.CancellationToken));
        Assert.Equal(CliApp.Failure, await CliApp.RunAsync(["touchstone", raw, "--step", "4", "--overwrite"], output, error, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_imported_transfer_function_runs_and_prints_its_values()
    {
        var installed = await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken);
        Assert.SkipWhen(installed.Count == 0, "ngspice is not installed.");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "divider.asc"), """
            Version 4
            SHEET 1 880 680
            WIRE 208 96 96 96
            WIRE 208 192 208 176
            WIRE 96 112 96 96
            FLAG 96 192 0
            FLAG 208 272 0
            FLAG 208 192 out
            SYMBOL voltage 96 96 R0
            SYMATTR InstName V1
            SYMATTR Value 10
            SYMBOL res 192 80 R0
            SYMATTR InstName R1
            SYMATTR Value 1k
            SYMBOL res 192 176 R0
            SYMATTR InstName R2
            SYMATTR Value 3k
            TEXT 0 300 Left 2 !.tf V(out) V1
            """);
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(CliApp.Success, await CliApp.RunAsync(["import", Path.Combine(_folder, "divider.asc")], output, error, TestContext.Current.CancellationToken));
        var exit = await CliApp.RunAsync(["run", Path.Combine(_folder, "divider"), "--simulator", "ngspice"], output, error, TestContext.Current.CancellationToken);

        Assert.True(exit == CliApp.Success, $"{output}\n{error}");
        var words = output.ToString().Split(['\n', ' ', '\r'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["gain", "other", "0.75", "Rin", "other", "Ω", "4000", "Rout", "other", "Ω", "750"], words[Array.IndexOf(words, "gain")..]);
    }
}
