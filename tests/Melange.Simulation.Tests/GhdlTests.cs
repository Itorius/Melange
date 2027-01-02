using Melange.Simulation.CodeBlocks;

namespace Melange.Simulation.Tests;

public sealed class GhdlTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("melange-ghdl-tests-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static HostEnvironment Host(HostOs os, IReadOnlyList<string> files, params string[] path) =>
        new(os, f => files.Contains(Path.GetFullPath(f)), _ => false, "/local", null, null, "/home/me", null, _ => null) { SearchPath = path };

    /// <summary>A stand-in for GHDL: a shell script.</summary>
    private string Script(string name, string version, string synth)
    {
        var path = Path.Combine(_folder.CreateSubdirectory(name).FullName, "ghdl");
        File.WriteAllText(path, $"#!/bin/sh\ncase \"$1\" in\n--version) echo '{version}';;\n*) {synth};;\nesac\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    [Fact]
    public void It_is_found_in_the_settings_then_the_path_then_the_usual_folders()
    {
        string[] files = [.. new[] { "/mine/bin/ghdl", "/nix/bin/ghdl", "/usr/bin/ghdl" }.Select(Path.GetFullPath)];
        var host = Host(HostOs.Linux, files, "/nix/bin", "/empty");

        Assert.Equal([(files[0], "user setting"), (files[1], "PATH"), (files[2], "known location")], GhdlLocator.Find(host, "/mine").Select(f => (f.Executable, f.Source)));
        Assert.Equal((files[2], "user setting"), GhdlLocator.Find(host, "/usr/bin/ghdl").Select(f => (f.Executable, f.Source)).First());
        Assert.Equal(files[1..], GhdlLocator.Find(host, "/wrong").Select(f => f.Executable));
        var installed = Path.GetFullPath(Path.Combine("/local", "Programs", GhdlLocator.InstallFolder, "bin", "ghdl.exe"));
        Assert.Equal([installed], GhdlLocator.Find(Host(HostOs.Windows, [installed])).Select(f => f.Executable));
    }

    [Theory]
    [InlineData("GHDL 4.1.0 (Ubuntu 4.1.0+dfsg-0ubuntu2.1) [Dunoon edition]", "4.1.0")]
    [InlineData("GHDL 6.1.0 (6.1.0.r0.g1234567) [Dunoon edition]", "6.1.0")]
    [InlineData("GHDL 7.0-dev (v6) [Dunoon edition]", "7.0")]
    [InlineData("Icarus Verilog version 12.0", null)]
    public void The_version_is_read(string line, string? version) => Assert.Equal(version, Ghdl.VersionIn([line]));

    [Fact]
    public async Task One_that_works_is_used_and_what_is_wrong_with_others_is_told()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-ins for GHDL are shell scripts.");
        const string Version = "GHDL 4.1.0 (tarball) [Dunoon edition]";
        var old = Script("old", "GHDL 0.37 (tarball) [Dunoon edition]", "echo \"ghdl:error: unknown command 'synth'\" >&2; exit 1");
        var good = Script("good", Version, "echo 'a remark' >&2; echo 'module trial'");
        var silent = Script("silent", Version, "exit 0");
        var other = Script("other", "hello", "exit 0");
        var host = Host(HostOs.Linux, [old, good, silent, other], Path.GetDirectoryName(old)!, Path.GetDirectoryName(good)!);

        var found = await new Ghdl(host).DetectAsync(Token);
        Assert.Equal((good, "4.1.0", null), (found?.Executable, found?.Version, found?.Problem));
        Assert.Equal("it could not turn a small entity into Verilog: ghdl:error: unknown command 'synth'", await ProblemOf(old));
        Assert.Equal("it could not turn a small entity into Verilog: it stopped with code 0", await ProblemOf(silent));
        Assert.Equal("it does not answer like GHDL.", await ProblemOf(other));
        Assert.Null(await new Ghdl(Host(HostOs.Linux, [])).DetectAsync(Token));

        async Task<string?> ProblemOf(string path) => (await new Ghdl(host, () => path).DetectAsync(Token))?.Problem;
    }

    /// <summary>With the GHDL of this computer, when it has one.</summary>
    [Fact]
    public async Task The_installed_one_turns_an_entity_into_Verilog()
    {
        var found = await new Ghdl(HostEnvironment.Current).DetectAsync(Token);
        Assert.SkipWhen(found is null, "There is no GHDL.");

        Assert.Null(found!.Problem);
    }
}
