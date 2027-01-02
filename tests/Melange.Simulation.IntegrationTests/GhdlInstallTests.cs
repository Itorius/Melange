using System.Runtime.InteropServices;
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.IntegrationTests;

/// <summary>
/// Downloads GHDL for Windows, checks it and installs it for the user as Settings > Simulators does. Runs only when MELANGE_INSTALL_GHDL is 1, since it
/// changes the computer; CI does that on Windows before the tests that need it. On other systems it goes to a folder that is deleted again.
/// </summary>
public sealed class GhdlInstallTests : IDisposable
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
    [Trait("Installs", "ghdl")]
    public async Task GHDL_is_unpacked_and_turns_an_entity_into_Verilog()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MELANGE_INSTALL_GHDL") == "1", "MELANGE_INSTALL_GHDL is not 1.");
        var token = TestContext.Current.CancellationToken;
        using var http = SimulatorInstaller.CreateClient();
        var download = GhdlDownloads.For(HostOs.Windows, Architecture.X64)!;

        var programs = OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") : Path.Combine(_folder, "my programs");
        var result = await new SimulatorInstaller(http, _folder, programs: programs).InstallAsync(download, cancellationToken: token);

        Assert.Equal(new InstallResult(InstallStatus.Finished), result);
        var installed = Path.Combine(programs, GhdlLocator.InstallFolder);
        Assert.True(File.Exists(Path.Combine(installed, "bin", "ghdl.exe")));
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // To be used, it has to turn an entity with the libraries of IEEE into Verilog.
        var found = await new Ghdl(HostEnvironment.Current, () => installed).DetectAsync(token);
        Assert.Equal((CppLocator.ConfiguredSource, download.Version), (found?.Source, found?.Version));
        Assert.True(found!.Problem is null, found.Problem);
    }
}
