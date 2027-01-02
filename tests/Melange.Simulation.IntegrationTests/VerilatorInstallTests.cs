using System.Runtime.InteropServices;
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.Process;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.IntegrationTests;

/// <summary>
/// Downloads Verilator for Windows, checks it and installs it for the user as Settings > Simulators does. Runs only when MELANGE_INSTALL_VERILATOR is 1,
/// since it changes the computer; CI does that on Windows before the tests that need it. On other systems it goes to a folder that is deleted again.
/// </summary>
public sealed class VerilatorInstallTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A virus scanner can still have a program that ran just now; the system empties the folder.
        }
    }

    [Fact]
    [Trait("Installs", "verilator")]
    public async Task Verilator_is_unpacked_and_its_module_counts()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MELANGE_INSTALL_VERILATOR") == "1", "MELANGE_INSTALL_VERILATOR is not 1.");
        var token = TestContext.Current.CancellationToken;
        using var http = SimulatorInstaller.CreateClient();
        var download = VerilatorDownloads.For(HostOs.Windows, Architecture.X64)!;

        var programs = OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") : Path.Combine(_folder, "my programs");
        var result = await new SimulatorInstaller(http, _folder, programs: programs).InstallAsync(download, cancellationToken: token);

        Assert.Equal(new InstallResult(InstallStatus.Finished), result);
        var installed = Path.Combine(programs, VerilatorLocator.InstallFolder);
        Assert.True(File.Exists(Path.Combine(installed, "include", "verilated.cpp")));
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var found = await new Verilator(HostEnvironment.Current, () => installed).DetectAsync(token);
        Assert.Equal((CppLocator.ConfiguredSource, download.Version), (found?.Source, found?.Version));
        Assert.True(found!.Problem is null, found.Problem);
        await CountAsync(found.Executable, VerilatorLocator.RootOf(HostEnvironment.Current, found.Executable)!, token);
    }

    [Fact]
    public async Task The_installed_Verilator_and_compiler_make_a_module_that_counts()
    {
        var token = TestContext.Current.CancellationToken;
        var found = await new Verilator(HostEnvironment.Current).DetectAsync(token);
        Assert.SkipWhen(found is not { Problem: null }, "There is no Verilator.");

        await CountAsync(found!.Executable, VerilatorLocator.RootOf(HostEnvironment.Current, found.Executable)!, token);
    }

    /// <summary>Turns a counter into a program with the C++ compiler, and runs it.</summary>
    private async Task CountAsync(string verilator, string root, CancellationToken token)
    {
        var compiler = await new CppCompiler(HostEnvironment.Current).DetectAsync(token);
        Assert.SkipWhen(compiler is not { Problem: null }, "There is no C++ compiler.");
        var work = Directory.CreateDirectory(Path.Combine(_folder, "work")).FullName;
        await File.WriteAllTextAsync(Path.Combine(work, "counter.v"), """
            module counter #(parameter WIDTH = 4) (input clk, output reg [WIDTH-1:0] q);
              initial q = 14;
              always @(posedge clk) q <= q + 1'b1;
            endmodule
            """, token);
        await File.WriteAllTextAsync(Path.Combine(work, "main.cpp"), """
            #include "Counter.h"
            #include <cstdio>
            int main()
            {
                VerilatedContext context;
                Counter counter(&context);
                for (int i = 0; i < 10; i++) {
                    counter.clk = i % 2;
                    counter.eval();
                }

                std::printf("q=%d\n", counter.q);
            }
            """, token);

        await RunAsync(verilator, Verilator.Arguments(["counter.v"], "counter", "Counter"), new() { ["VERILATOR_ROOT"] = root });
        foreach (var file in new[] { "verilated.cpp", "verilated_threads.cpp", "verilated_save.cpp" })
        {
            File.Copy(Path.Combine(root, "include", file), Path.Combine(work, file));
        }

        var program = Path.Combine(work, "count.exe");
        await RunAsync(compiler!.Executable, ["-std=c++17", "-O1", "-w", "-I.", .. Verilator.CompilerArguments(root), .. OperatingSystem.IsWindows() ? new[] { "-static" } : ["-pthread"],
            .. Directory.GetFiles(work, "*.cpp").Select(f => Path.GetFileName(f)!), "-o", "count.exe"], []);

        Assert.Equal(["q=3"], await RunAsync(program, [], [])); // Five edges from 14, with four bits.

        async Task<List<string>> RunAsync(string executable, IReadOnlyList<string> arguments, Dictionary<string, string> environment)
        {
            var lines = new List<string>();
            environment["PATH"] = Path.GetDirectoryName(executable) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            var ended = await ProcessRunner.RunAsync(executable, arguments, work, line =>
            {
                lines.Add(line.Text);
                return ValueTask.CompletedTask;
            }, TimeSpan.FromMinutes(2), null, token, environment);
            Assert.True(ended.ExitCode == 0, $"{executable} stopped with {ended.ExitCode}:\n{string.Join('\n', lines)}");
            return lines;
        }
    }
}
