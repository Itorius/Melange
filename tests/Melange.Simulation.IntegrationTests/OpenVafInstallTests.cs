using System.Runtime.InteropServices;
using Melange.Simulation.Provisioning;
using Melange.Simulation.VerilogA;

namespace Melange.Simulation.IntegrationTests;

/// <summary>
/// Downloads OpenVAF, checks it and unpacks it as Settings > Simulators does, but to a folder of its own that is deleted again. Runs only when
/// MELANGE_INSTALL_OPENVAF is 1, to leave its makers' server alone.
/// </summary>
public sealed class OpenVafInstallTests : IDisposable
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
    [Trait("Installs", "openvaf")]
    public async Task OpenVAF_is_unpacked_and_starts()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MELANGE_INSTALL_OPENVAF") == "1", "MELANGE_INSTALL_OPENVAF is not 1.");
        var download = OpenVafDownloads.For(HostEnvironment.Current.Os, RuntimeInformation.OSArchitecture);
        Assert.SkipWhen(download is null, "Melange does not install OpenVAF on this system.");

        using var http = SimulatorInstaller.CreateClient();
        var result = await new SimulatorInstaller(http, _folder, programs: _folder).InstallAsync(download!, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(new InstallResult(InstallStatus.Finished), result);
        var host = HostEnvironment.Current with { LocalAppData = null, ProgramFiles = null, SearchPath = [] };
        var found = Assert.Single(await new OpenVafCompiler(host, _folder, () => Path.Combine(_folder, OpenVafLocator.InstallFolder)).DetectAsync(TestContext.Current.CancellationToken), f => f.Source == "user setting");
        Assert.NotNull(found.Version);
    }
}
