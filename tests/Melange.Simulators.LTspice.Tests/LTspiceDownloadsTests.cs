using System.Runtime.InteropServices;
using Melange.Simulation;

namespace Melange.Simulators.LTspice.Tests;

public class LTspiceDownloadsTests
{
    [Fact]
    public void The_Windows_installer_comes_from_Analog_Devices_under_its_own_version()
    {
        var download = LTspiceDownloads.For(HostOs.Windows, Architecture.X64)!;

        Assert.True(download.Allows(download.Url));
        Assert.True(download.Allows(LTspiceDownloads.Page));
        Assert.Equal(64, download.Sha256.Length);
        // Only an address with the version in it keeps its hash.
        Assert.Contains(download.Version, download.Url.AbsolutePath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HostOs.Windows, Architecture.Arm64)]
    [InlineData(HostOs.MacOS, Architecture.Arm64)]
    [InlineData(HostOs.Linux, Architecture.X64)]
    public void Elsewhere_there_is_none(HostOs os, Architecture architecture) => Assert.Null(LTspiceDownloads.For(os, architecture));
}
