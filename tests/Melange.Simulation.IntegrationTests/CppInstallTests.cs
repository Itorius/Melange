using System.Runtime.InteropServices;
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.IntegrationTests;

/// <summary>
/// Downloads the C++ compiler for Windows, checks it and unpacks it as Settings > Simulators does, but to a folder of its own that is deleted again. Runs
/// only when MELANGE_INSTALL_CPP is 1. On other systems than Windows it is unpacked, but cannot be started.
/// </summary>
public sealed class CppInstallTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    [Trait("Installs", "cpp")]
    public async Task W64devkit_is_unpacked_and_makes_a_library()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MELANGE_INSTALL_CPP") == "1", "MELANGE_INSTALL_CPP is not 1.");
        var token = TestContext.Current.CancellationToken;
        using var http = SimulatorInstaller.CreateClient();
        var download = CppDownloads.For(HostOs.Windows, Architecture.X64)!;

        var result = await new SimulatorInstaller(http, _folder, programs: Path.Combine(_folder, "my programs")).InstallAsync(download, cancellationToken: token);

        Assert.Equal(new InstallResult(InstallStatus.Finished), result);
        var installed = Path.Combine(_folder, "my programs", CppDownloads.InstallFolder);
        Assert.True(File.Exists(Path.Combine(installed, "bin", "g++.exe")));
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var found = await new CppCompiler(HostEnvironment.Current, () => installed).DetectAsync(token);
        Assert.Equal((CppLocator.ConfiguredSource, "16.2.0", null), (found?.Source, found?.Version, found?.Problem));

        // Its linker takes only letters of the language Windows is set to, and no language has both of these.
        var moved = Path.Combine(_folder, "č日");
        await MoveAsync(installed, moved, token);
        found = await new CppCompiler(HostEnvironment.Current, () => moved).DetectAsync(token);
        Assert.StartsWith("its linker cannot read the name of its folder", found?.Problem, StringComparison.Ordinal);
    }

    /// <summary>Windows refuses to move a folder while a file in it is open, and a virus scanner can still have the programs that ran just now.</summary>
    private static async Task MoveAsync(string from, string to, CancellationToken token)
    {
        for (var tries = 30; ; tries--)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (IOException) when (tries > 1)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
    }
}
