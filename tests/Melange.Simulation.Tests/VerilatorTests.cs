using Melange.Library.CodeBlocks;
using Melange.Simulation.CodeBlocks;

namespace Melange.Simulation.Tests;

public sealed class VerilatorTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("melange-verilator-tests-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static HostEnvironment Host(HostOs os, IReadOnlyList<string> files, params string[] path) =>
        new(os, f => files.Contains(Path.GetFullPath(f)), _ => false, "/local", null, null, "/home/me", null, _ => null) { SearchPath = path };

    /// <summary>A stand-in for Verilator with its library around it: a shell script that writes a class when it is to work.</summary>
    private (string Executable, string Library) Script(string name, string version = "Verilator 5.020 2024-01-01 rev (Debian 5.020-1)", bool works = true)
    {
        var folder = _folder.CreateSubdirectory(name);
        var path = Path.Combine(folder.CreateSubdirectory("bin").FullName, "verilator_bin");
        File.WriteAllText(path, $"#!/bin/sh\ncase \"$1\" in\n--version) echo '{version}';;\n*) {(works ? "[ \"$VERILATOR_ROOT\" = '" + folder.FullName + "' ] && : > Trial.h" : "echo '%Error: trial.v:1:1: no' >&2; exit 1")};;\nesac\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return (path, Path.Combine(folder.FullName, "include", "verilated.h"));
    }

    [Fact]
    public void Its_program_is_found_and_not_the_script()
    {
        string[] files = [.. new[] { "/mine/verilator/bin/verilator_bin", "/nix/share/verilator/bin/verilator_bin", "/usr/bin/verilator_bin", "/usr/bin/verilator" }.Select(Path.GetFullPath)];
        var host = Host(HostOs.Linux, files, "/nix/bin", "/empty");

        Assert.Equal(files[..3], VerilatorLocator.Find(host, "/mine/verilator").Select(f => f.Executable));
        Assert.Equal((files[2], "user setting"), VerilatorLocator.Find(host, "/usr/bin/verilator").Select(f => (f.Executable, f.Source)).First());
        Assert.Equal(files[1..3], VerilatorLocator.Find(host, "/wrong").Select(f => f.Executable));
        var installed = Path.GetFullPath(Path.Combine("/local", "Programs", VerilatorLocator.InstallFolder, "bin", "verilator_bin.exe"));
        Assert.Equal([installed], VerilatorLocator.Find(Host(HostOs.Windows, [installed])).Select(f => f.Executable));
    }

    [Fact]
    public void Its_library_is_around_it_or_where_packages_have_it()
    {
        var host = Host(HostOs.Linux, [Path.GetFullPath("/usr/share/verilator/include/verilated.h"), Path.GetFullPath("/opt/v/include/verilated.h")]);

        Assert.Equal("/usr/share/verilator", VerilatorLocator.RootOf(host, "/usr/bin/verilator_bin")?.Replace('\\', '/'));
        Assert.NotNull(VerilatorLocator.RootOf(host, "/opt/v/bin/verilator_bin"));
        Assert.Null(VerilatorLocator.RootOf(host, "/other/bin/verilator_bin"));
        var windows = VerilatorLocator.RootOf(new(HostOs.Windows, _ => true, _ => true, null, null, null, null, null, _ => null), Path.Combine("my programs", "v\\w", "bin", "verilator_bin.exe"));
        Assert.Equal("my programs/v/w", windows);
    }

    [Theory]
    [InlineData("Verilator 5.020 2024-01-01 rev (Debian 5.020-1)", "5.020")]
    [InlineData("Verilator 5.054 2026-12-01 rev v5.054", "5.054")]
    [InlineData("Icarus Verilog version 12.0", null)]
    public void The_version_is_read(string line, string? version) => Assert.Equal(version, Verilator.VersionIn([line]));

    [Fact]
    public void Its_mistakes_are_read_with_their_place() => Assert.Equal(
        [
            "counter.v:5: syntax error, unexpected ';'",
            "parts/my file.sv:12: Nothing in a block can wait for a time or an event. Use an input as the clock.",
            "x.v:3: Cannot find file containing module: 'leaf'",
            "Parameters from the command line were not found in the design: W",
        ],
        Verilator.ErrorsIn(
        [
            "%Warning-WIDTHTRUNC: ./counter.v:4:3: Operator ASSIGN expects 2 bits",
            "%Error: ./counter.v:5:12: syntax error, unexpected ';'",
            "    5 |   assign q = ;",
            "%Error-STMTDLY: ./parts/my file.sv:12:5: Unsupported: Ignoring delay on this delayed statement.",
            "%Error-MODMISSING: ./x.v:3:3: Cannot find file containing module: 'leaf'",
            "%Error: Parameters from the command line were not found in the design: W",
            "%Error: Exiting due to 4 error(s)",
        ]).Select(e => e.ToString()));

    [Fact]
    public void A_pin_is_connected_by_the_name_that_Verilator_has_for_it()
    {
        var block = CodeBlock.Read(new("m.v", "module m(input class, input a__b, output [3:0] q, output [8:1] w); endmodule"), [])!;
        const string Header = "    VL_IN8(&__SYM__class,0,0);\n    VL_IN8(&a___05Fb,0,0);\n    VL_OUT8(&q,3,0);\n    VL_OUT8(&w,8,1);\n";

        var (header, errors) = VerilogCompiler.Connect(block, Header, ["Vmelange.cpp"]);
        Assert.Empty(errors);
        Assert.Equal("#pragma once\n#include \"Vmelange.cpp\"\n#define MELANGE_PIN_0 __SYM__class\n#define MELANGE_PIN_1 a___05Fb\n#define MELANGE_PIN_2 q\n#define MELANGE_PIN_3 w\n", header);

        errors = VerilogCompiler.Connect(block, Header.Replace("q,3,0", "q,4,0", StringComparison.Ordinal).Replace("&w", "&v", StringComparison.Ordinal), []).Errors;
        Assert.Equal(2, errors.Count);
        Assert.Contains("q has 5 bits, and Melange read 4", errors[0].Message, StringComparison.Ordinal);
        Assert.Contains("w is not in", errors[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_works_is_used_and_what_is_wrong_with_others_is_told()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-ins for Verilator are shell scripts.");
        var (broken, good, old, other, alone) = (Script("broken", works: false), Script("good"), Script("old", "Verilator 4.038 2020-07-11"), Script("other", "hello"), Script("alone"));
        string[] files = [broken.Executable, broken.Library, good.Executable, good.Library, old.Executable, old.Library, other.Executable, other.Library, alone.Executable];
        var host = Host(HostOs.Linux, files, Path.GetDirectoryName(broken.Executable)!, Path.GetDirectoryName(good.Executable)!);

        var found = await new Verilator(host).DetectAsync(Token);
        Assert.Equal((good.Executable, "5.020", null), (found?.Executable, found?.Version, found?.Problem));
        Assert.Equal("it could not read a small module: %Error: trial.v:1:1: no", await ProblemOf(broken.Executable));
        Assert.Equal("it is too old. Blocks need version 5 or later.", await ProblemOf(old.Executable));
        Assert.Equal("it does not answer like Verilator.", await ProblemOf(other.Executable));
        Assert.Equal("its folder include, which comes with it, is not beside it.", await ProblemOf(alone.Executable));
        Assert.Null(await new Verilator(Host(HostOs.Linux, [])).DetectAsync(Token));

        async Task<string?> ProblemOf(string path) => (await new Verilator(host, () => path).DetectAsync(Token))?.Problem;
    }

    /// <summary>With the Verilator of this computer, when it has one.</summary>
    [Fact]
    public async Task The_installed_one_reads_a_module()
    {
        var found = await new Verilator(HostEnvironment.Current).DetectAsync(Token);
        Assert.SkipWhen(found is null, "There is no Verilator.");

        Assert.Null(found!.Problem);
    }
}
