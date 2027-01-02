using Melange.Simulation.CodeBlocks;

namespace Melange.Simulation.Tests;

public sealed class CppCompilerTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("melange-cpp-tests-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static HostEnvironment Host(HostOs os, IReadOnlyList<string> files, params string[] path) =>
        new(os, files.Contains, f => files.Any(x => x.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.Ordinal)), @"C:\local", @"C:\programs", null, "/home/me", null, _ => null) { SearchPath = path };

    /// <summary>A stand-in for g++: a shell script. It makes the file after <c>-o</c> when it is to work.</summary>
    private string Script(string name, bool works, string version = "g++ (Ubuntu 13.3.0-6ubuntu2~24.04) 13.3.0", string target = "x86_64-w64-mingw32")
    {
        var path = Path.Combine(_folder.CreateSubdirectory(name).FullName, "g++");
        File.WriteAllText(path, $"#!/bin/sh\ncase \"$1\" in\n--version) echo '{version}';;\n-dumpmachine) echo '{target}';;\n*) {(works ? "for last; do :; done; : > \"$last\"" : "echo 'trial.cpp:1:10: fatal error: cmath: No such file or directory' >&2; exit 1")};;\nesac\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    [Fact]
    public void It_is_found_at_the_users_choice_then_in_PATH_then_where_Melange_puts_it()
    {
        string At(params string[] parts) => Path.Combine(parts);
        string[] files = [At("/opt/gcc", "bin", "g++"), At("/usr/mine", "clang++"), At("/usr/bin", "g++")];
        var host = Host(HostOs.Linux, files, "/usr/mine", "/usr/other");

        Assert.Equal(files, CppLocator.Find(host, "/opt/gcc").Select(f => f.Executable));
        Assert.Equal([files[1], files[2]], CppLocator.Find(host, "/wrong").Select(f => f.Executable));
        Assert.Equal([files[1]], CppLocator.Find(host with { Os = HostOs.MacOS, SearchPath = ["/usr/bin", "/usr/mine"] }).Select(f => f.Executable));
        var installed = At(@"C:\local", "Programs", CppDownloads.InstallFolder, "bin", "g++.exe");
        Assert.Equal([installed], CppLocator.Find(Host(HostOs.Windows, [installed])).Select(f => f.Executable));
    }

    [Theory]
    [InlineData("g++ (GCC) 16.2.0", "16.2.0")]
    [InlineData("g++ (GCC) 14.2.1 20240912 (Red Hat 14.2.1-3)", "14.2.1")]
    [InlineData("g++.exe (Rev1, Built by MSYS2 project) 14.2.0", "14.2.0")]
    [InlineData("Ubuntu clang version 18.1.3 (1ubuntu1)", "18.1.3")]
    [InlineData("Apple clang version 17.0.0 (clang-1700.0.13.5)", "17.0.0")]
    [InlineData("Microsoft (R) C/C++ Optimizing Compiler Version 19.44.35207 for x64", null)]
    [InlineData("", null)]
    public void The_version_is_read(string line, string? version) => Assert.Equal(version, CppCompiler.VersionIn([line, "Copyright 2026"]));

    [Fact]
    public void The_linkers_own_line_is_told()
    {
        Assert.Equal("ld: cannot find crt2.o", CppCompiler.MistakeIn(["", "ld: cannot find crt2.o", "collect2: error: ld returned 1 exit status"]));
        Assert.Equal("a.cpp:1: error: no", CppCompiler.MistakeIn(["a.cpp: In function f", "a.cpp:1: error: no"]));
        Assert.Null(CppCompiler.MistakeIn([]));
    }

    [Fact]
    public void Mistakes_have_their_file_and_line()
    {
        var errors = CppCompiler.ErrorsIn(
        [
            "In file included from melange_entry.cpp:3:",
            "pid.cpp: In member function 'virtual void Pid::changed()':",
            "pid.cpp:12:9: error: expected ';' before '}' token",
            "   12 |     n = 1",
            "./parts/a.h:3: fatal error: none.h: No such file or directory",
            "pid.cpp:14:1: note: declared here",
            "/usr/bin/ld: /tmp/x.o: in function `Pid::changed()':",
            "melange_entry.cpp:(.text+0x12): undefined reference to `helper(int)'",
            "collect2: error: ld returned 1 exit status",
        ]);
        Assert.Equal(["pid.cpp:12: expected ';' before '}' token", "parts/a.h:3: none.h: No such file or directory", "helper(int) is declared, but it is not in the source."], errors.Select(e => e.ToString()));
    }

    [Theory]
    [InlineData("x86_64-w64-mingw32", null)]
    [InlineData("x86_64-w64-windows-gnu", null)]
    [InlineData("i686-w64-mingw32", "needs 64-bit ones")]
    [InlineData("aarch64-w64-mingw32", "needs 64-bit ones")]
    [InlineData("x86_64-pc-cygwin", "needs those of MinGW")]
    [InlineData("x86_64-pc-windows-msvc", "needs those of MinGW")]
    public void A_compiler_for_another_system_is_no_use_on_Windows(string target, string? problem)
    {
        var found = CppCompiler.ProblemOfTarget(target);

        Assert.Equal(problem is null, found is null);
        Assert.Contains(problem ?? "", found ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_that_works_is_used_before_one_that_does_not()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-ins for g++ are shell scripts.");
        string[] files = [Script("broken", works: false), Script("good", works: true)];
        var host = Host(HostOs.Linux, files, [.. files.Select(f => Path.GetDirectoryName(f)!)]);

        Assert.Equal((files[1], "13.3.0", null), Parts(await new CppCompiler(host).DetectAsync(Token)));

        // The user's choice stays, and what is wrong with it is told.
        const string Problem = "it could not make a small library: trial.cpp:1:10: fatal error: cmath: No such file or directory";
        Assert.Equal((files[0], "13.3.0", Problem), Parts(await new CppCompiler(host, () => files[0]).DetectAsync(Token)));
        Assert.Equal((files[0], "13.3.0", Problem), Parts(await new CppCompiler(Host(HostOs.Linux, files, Path.GetDirectoryName(files[0])!)).DetectAsync(Token)));
        Assert.Null(await new CppCompiler(Host(HostOs.Linux, [])).DetectAsync(Token));

        static (string?, string?, string?) Parts(SimulatorInstallation? i) => (i?.Executable, i?.Version, i?.Problem);
    }

    [Fact]
    public async Task What_is_no_compiler_is_told()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-ins for g++ are shell scripts.");
        string[] files = [Script("other", works: true, version: "hello"), Script("cygwin", works: true, target: "x86_64-pc-cygwin"), Path.Combine(_folder.FullName, "text")];
        await File.WriteAllTextAsync(files[2], "no program", Token);

        Assert.Equal("it does not answer like g++ or clang++.", (await new CppCompiler(Host(HostOs.Linux, files), () => files[0]).DetectAsync(Token))?.Problem);
        Assert.StartsWith("it makes programs for x86_64-pc-cygwin", (await new CppCompiler(Host(HostOs.Windows, files), () => files[1]).DetectAsync(Token))?.Problem, StringComparison.Ordinal);
        Assert.NotNull((await new CppCompiler(Host(HostOs.Linux, files), () => files[2]).DetectAsync(Token))?.Problem);
    }

    /// <summary>With the compiler of this computer, when it has one.</summary>
    [Fact]
    public async Task The_installed_compiler_makes_a_library()
    {
        var found = await new CppCompiler(HostEnvironment.Current).DetectAsync(Token);
        Assert.SkipWhen(found is null, "There is no C++ compiler.");

        Assert.Null(found!.Problem);
        Assert.NotNull(found.Version);
    }
}
