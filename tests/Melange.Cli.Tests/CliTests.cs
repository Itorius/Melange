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
    [InlineData("import")]
    [InlineData("import|x.mproj")]
    [InlineData("export")]
    [InlineData("vectors|a.raw|--max-point|4")]
    [InlineData("netlist|x.mproj|--simulator|ngspice")]
    [InlineData("run|x.mproj|--timeout|1e20")]
    [InlineData("run|x.mproj|--timeout|Infinity")]
    [InlineData("optimize")]
    [InlineData("optimize|x.mproj|--timeout|0")]
    [InlineData("run|x.mproj|--save")]
    [InlineData("netlist|x.mproj|--allow-models")]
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
    public async Task A_profile_without_goals_cannot_be_optimized()
    {
        var (exit, text, err) = await Run("optimize", Repo.Path("samples", "rc-lowpass"), "--profile", "Transient");
        Assert.Equal((CliApp.Failure, ""), (exit, text));
        Assert.StartsWith("Transient has nothing to optimize.", err, StringComparison.Ordinal);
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
    public async Task Netlist_can_be_written_for_ngspice()
    {
        var (exit, text, err) = await Run("netlist", Repo.Path("samples", "rc-lowpass"), "--profile", "Transient", "--dialect", "ngspice");

        Assert.Equal(CliApp.Success, exit);
        Assert.Equal("", err);
        Assert.Contains("\n.tran ", text, StringComparison.Ordinal);
        Assert.Contains("\nVmelange_i_R1 in ", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vectors_reads_the_raw_files_of_ngspice()
    {
        var (exit, text, _) = await Run("vectors", Repo.Path("tests", "fixtures", "ngspice", "tran.raw"), "--names", "V(out)", "--max-points", "2");

        Assert.Equal(CliApp.Success, exit);
        Assert.StartsWith("time\tV(out)\n", text, StringComparison.Ordinal);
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
        await File.WriteAllTextAsync(project, (await File.ReadAllTextAsync(project, TestContext.Current.CancellationToken)).Replace("\"simulator\": \"ltspice\"", "\"simulator\": \"qspice\"", StringComparison.Ordinal), TestContext.Current.CancellationToken);

        var (exit, _, err) = await Run("netlist", folder, "--profile", "Transient");

        Assert.Equal(CliApp.Failure, exit);
        Assert.Contains("qspice", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vectors_reports_unknown_names_and_files()
    {
        Assert.Equal(CliApp.Usage, (await Run("vectors", Repo.Path("tests", "fixtures", "ltspice", "tran.raw"), "--names", "V(nope)")).Exit);
        Assert.Equal(CliApp.Failure, (await Run("vectors", Repo.Path("tests", "fixtures", "ltspice", "tran.net"))).Exit);
    }

    [Fact]
    public async Task Export_writes_an_LTspice_schematic_and_replaces_files_only_when_told_to()
    {
        var folder = Repo.CopySample("rc-lowpass");
        try
        {
            var (exit, text, err) = await Run("export", folder, "--profile", "Bode");
            Assert.Equal(CliApp.Success, exit);
            Assert.Equal("", err);
            var file = Path.Combine(folder, "rc-lowpass.asc");
            Assert.StartsWith(file, text, StringComparison.Ordinal);
            Assert.All(text.Split('\n', StringSplitOptions.RemoveEmptyEntries), f => Assert.True(File.Exists(f)));
            Assert.Contains("!.ac ", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), StringComparison.Ordinal);

            (exit, _, err) = await Run("export", folder);
            Assert.Equal(CliApp.Failure, exit);
            Assert.Contains("--overwrite", err, StringComparison.Ordinal);

            Assert.Equal(CliApp.Success, (await Run("export", folder, "--overwrite")).Exit);
            Assert.Contains("!.tran ", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Import_makes_a_project_that_netlists_and_leaves_the_schematic_alone()
    {
        var folder = Directory.CreateTempSubdirectory("melange-cli-import-").FullName;
        try
        {
            const string Asc = "WIRE 0 16 0 0\nWIRE 16 0 0 0\nWIRE 16 16 16 0\nFLAG 16 0 in\nFLAG 0 96 0\nFLAG 16 96 0\n" +
                "SYMBOL voltage 0 0 R0\nSYMATTR InstName V1\nSYMATTR Value 5\nSYMBOL res 0 0 R0\nSYMATTR InstName R1\nSYMATTR Value 1M\n" +
                "TEXT 0 99 Left 2 !.op\nLINE Normal 0 0 16 16\n";
            var file = Path.Combine(folder, "load.asc");
            await File.WriteAllTextAsync(file, Asc, TestContext.Current.CancellationToken);

            var (exit, text, err) = await Run("import", file);
            Assert.Equal(CliApp.Success, exit);
            Assert.Contains("Profiles: Operating point", text, StringComparison.Ordinal);
            Assert.Contains("1 drawn shape was left out", err, StringComparison.Ordinal);
            Assert.Equal(Asc, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));

            var (_, netlist, _) = await Run("netlist", Path.Combine(folder, "load"));
            Assert.Contains("R1 in 0 1m\nV1 in 0 5\n", netlist, StringComparison.Ordinal);

            // A second import does not overwrite the first.
            (exit, _, err) = await Run("import", file);
            Assert.Equal(CliApp.Failure, exit);
            Assert.Contains("--output", err, StringComparison.Ordinal);
            Assert.Equal(CliApp.Success, (await Run("import", file, "--output", Path.Combine(folder, "again"))).Exit);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
