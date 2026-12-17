namespace Melange.Cli.Tests;

public class CliTests
{
    private static async Task<(int Exit, string Out, string Err)> Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await CliApp.RunAsync(args, output, error, TestContext.Current.CancellationToken);
        return (exit, output.ToString().ReplaceLineEndings("\n"), error.ToString());
    }

    [Fact]
    public async Task Netlist_matches_the_golden_file()
    {
        var (exit, text, err) = await Run("netlist", Repo.Path("samples", "rc-lowpass"), "--profile", "Transient");

        Assert.Equal(CliApp.Success, exit);
        Assert.Equal("", err);
        var golden = Repo.Path("tests", "Melange.Cli.Tests", "golden", "rc-lowpass", "ltspice.net");
        if (Environment.GetEnvironmentVariable("MELANGE_UPDATE_GOLDENS") == "1")
        {
            await File.WriteAllTextAsync(golden, text, TestContext.Current.CancellationToken);
        }

        Assert.Equal((await File.ReadAllTextAsync(golden, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n"), text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("frobnicate")]
    [InlineData("netlist")]
    [InlineData("netlist|x.mproj|--profile")]
    [InlineData("vectors|a.raw|b.raw")]
    [InlineData("vectors|a.raw|--max-point|4")]
    [InlineData("netlist|x.mproj|--simulator|ngspice")]
    [InlineData("run|x.mproj|--timeout|1e20")]
    [InlineData("run|x.mproj|--timeout|Infinity")]
    public async Task Usage_errors_exit_with_2(string args)
    {
        Assert.Equal(CliApp.Usage, (await Run(args.Split('|', StringSplitOptions.RemoveEmptyEntries))).Exit);
    }

    [Fact]
    public async Task Ambiguous_or_unknown_profile_is_a_usage_error()
    {
        var (exit, _, err) = await Run("netlist", Repo.Path("samples", "rc-lowpass"));
        Assert.Equal(CliApp.Usage, exit);
        Assert.Contains("Transient, Bode", err, StringComparison.Ordinal);

        Assert.Equal(CliApp.Usage, (await Run("netlist", Repo.Path("samples", "rc-lowpass"), "--profile", "Nope")).Exit);
    }

    [Fact]
    public async Task Diagnostics_name_the_component()
    {
        var folder = Repo.CopySample("rc-lowpass");
        var sheet = Path.Combine(folder, "sheets", "top.msch");
        await File.WriteAllTextAsync(sheet, (await File.ReadAllTextAsync(sheet, TestContext.Current.CancellationToken)).Replace("\"value\": \"1k\"", "\"value\": \"1k%\"", StringComparison.Ordinal), TestContext.Current.CancellationToken);

        var (exit, _, err) = await Run("netlist", folder, "--profile", "Transient");

        Assert.Equal(CliApp.Failure, exit);
        Assert.Contains("component.invalid-parameter", err, StringComparison.Ordinal);
        Assert.Contains("[R1]", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_project_fails_with_a_diagnostic()
    {
        var (exit, _, err) = await Run("netlist", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mproj"));

        Assert.Equal(CliApp.Failure, exit);
        Assert.Contains("io.missing-file", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vectors_prints_sampled_columns_from_any_LTspice_raw_file()
    {
        var (exit, text, _) = await Run("vectors", Repo.Path("tests", "fixtures", "ltspice", "tran.raw"), "--names", "v(out)", "--max-points", "4");

        Assert.Equal(CliApp.Success, exit);
        var lines = text.TrimEnd().Split('\n');
        Assert.Equal("time\tV(out)", lines[0]);
        Assert.Equal(5, lines.Length);
        Assert.StartsWith("0.0005\t0.993862", lines[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vectors_of_stepped_and_AC_results()
    {
        var (_, stepped, _) = await Run("vectors", Repo.Path("tests", "fixtures", "ltspice", "stepped.raw"), "--names", "V(out)", "--max-points", "2");
        Assert.Equal("step\ttime\tV(out)", stepped.Split('\n')[0]);
        Assert.Contains("r=4000\t0.0002\t", stepped, StringComparison.Ordinal);

        var (_, ac, _) = await Run("vectors", Repo.Path("tests", "fixtures", "ltspice", "ac.raw"), "--names", "V(out)", "--max-points", "2");
        Assert.Equal("frequency\tmag(V(out))\tphase(V(out))", ac.Split('\n')[0]);
    }

    [Fact]
    public async Task Scale_named_in_names_is_not_printed_twice()
    {
        var (_, text, _) = await Run("vectors", Repo.Path("tests", "fixtures", "ltspice", "tran.raw"), "--names", "time,V(out)", "--max-points", "2");

        Assert.Equal("time\tV(out)", text.Split('\n')[0]);
    }

    [Fact]
    public async Task Raw_file_with_dots_in_its_name_uses_its_own_log()
    {
        var folder = Path.Combine(Path.GetTempPath(), "melange-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.Copy(Repo.Path("tests", "fixtures", "ltspice", "stepped.raw"), Path.Combine(folder, "rc.v2.raw"));
        File.Copy(Repo.Path("tests", "fixtures", "ltspice", "stepped.log"), Path.Combine(folder, "rc.v2.log"));

        var (exit, text, _) = await Run("vectors", Path.Combine(folder, "rc.v2.raw"), "--names", "V(out)", "--max-points", "1");

        Assert.Equal(CliApp.Success, exit);
        Assert.Contains("r=2000", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Project_preferring_an_unknown_simulator_is_a_failure_not_a_usage_error()
    {
        var folder = Repo.CopySample("rc-lowpass");
        var project = Path.Combine(folder, "rc-lowpass.mproj");
        await File.WriteAllTextAsync(project, (await File.ReadAllTextAsync(project, TestContext.Current.CancellationToken)).Replace("\"simulator\": \"ltspice\"", "\"simulator\": \"ngspice\"", StringComparison.Ordinal), TestContext.Current.CancellationToken);

        var (exit, _, err) = await Run("netlist", folder, "--profile", "Transient");

        Assert.Equal(CliApp.Failure, exit);
        Assert.Contains("ngspice", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vectors_reports_unknown_names_and_files()
    {
        Assert.Equal(CliApp.Usage, (await Run("vectors", Repo.Path("tests", "fixtures", "ltspice", "tran.raw"), "--names", "V(nope)")).Exit);
        Assert.Equal(CliApp.Failure, (await Run("vectors", Repo.Path("tests", "fixtures", "ltspice", "tran.net"))).Exit);
    }
}
