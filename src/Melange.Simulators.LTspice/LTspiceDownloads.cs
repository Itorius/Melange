using System.Runtime.InteropServices;
using Melange.Simulation;
using Melange.Simulation.Provisioning;

namespace Melange.Simulators.LTspice;

/// <summary>Analog Devices' LTspice installers, for installing LTspice from Melange.</summary>
public static class LTspiceDownloads
{
    /// <summary>Analog Devices' page with every LTspice download.</summary>
    public static Uri Page { get; } = new("https://www.analog.com/en/resources/design-tools-and-calculators/ltspice-simulator.html");

    /// <summary>
    /// The installer Melange can download and open; null when there is none, and the user goes to <see cref="Page"/>.
    /// That is so on Windows on Arm, which the installer refuses; on macOS, where the package is replaced under the same
    /// address and is not signed in Analog Devices' name, so there is nothing to check it against; and on Linux, where
    /// LTspice needs Wine.
    /// To offer a newer version, change the version, address, size and hash together.
    /// </summary>
    public static SimulatorDownload? For(HostOs os, Architecture architecture) => (os, architecture) switch
    {
        (HostOs.Windows, Architecture.X64) => new SimulatorDownload(
            LTspiceBackend.SimulatorId,
            "LTspice",
            "Analog Devices",
            "26.2.1",
            new Uri("https://ltspice.analog.com/download/26.2.1/LTspice64.msi"),
            "analog.com",
            141_890_560,
            "33B68384DA4B8133C31867097374A1DAB3E7B86040544A0D2F2E5CA7385E2E20"),
        _ => null,
    };
}
