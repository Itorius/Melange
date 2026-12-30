using System.Runtime.InteropServices;
using Melange.Simulation.Provisioning;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>
/// Installs ngspice for the user as Settings > Simulators does: the real download, its check, and unpacking it. Runs only when
/// MELANGE_INSTALL_NGSPICE is 1, since it changes the computer; CI does that on Windows before the tests that need ngspice.
/// </summary>
public sealed class NgspiceInstallTests : IDisposable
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
    [Trait("Installs", "ngspice")]
    public async Task Ngspice_is_installed_and_found()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MELANGE_INSTALL_NGSPICE") == "1", "MELANGE_INSTALL_NGSPICE is not 1.");
        var download = NgspiceDownloads.For(HostEnvironment.Current.Os, RuntimeInformation.OSArchitecture);
        Assert.SkipWhen(download is null, "Melange does not install ngspice on this system.");

        using var http = SimulatorInstaller.CreateClient();
        var result = await new SimulatorInstaller(http, _folder).InstallAsync(download!, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(new InstallResult(InstallStatus.Finished), result);
        var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        var found = await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken);
        var installed = Assert.Single(found, i => i.Executable.StartsWith(programs, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(download!.Version, installed.Version);
    }
}
