using System.Runtime.InteropServices;
using Melange.Simulation;
using Melange.Simulation.Provisioning;

namespace Melange.Simulators.Ngspice;

/// <summary>The ngspice project's builds, for installing ngspice from Melange.</summary>
public static class NgspiceDownloads
{
    /// <summary>ngspice's page with its downloads, and how to get it on other systems.</summary>
    public static Uri Page { get; } = new("https://ngspice.sourceforge.io/download.html");

    /// <summary>
    /// The archive Melange can download and unpack, to where <see cref="NgspiceLocator"/> looks; null when there is none, as on Linux and
    /// macOS, where package managers have ngspice.
    /// The address is the one under <c>old-releases</c>, which stays when a newer version comes out. To offer that one, change the
    /// version, address, size and hash together.
    /// </summary>
    public static SimulatorDownload? For(HostOs os, Architecture architecture) => (os, architecture) switch
    {
        (HostOs.Windows, Architecture.X64) => new SimulatorDownload(
            NgspiceBackend.SimulatorId,
            "ngspice",
            "the ngspice project",
            "47",
            new Uri("https://downloads.sourceforge.net/project/ngspice/ng-spice-rework/old-releases/47/ngspice-47_64.7z"),
            "sourceforge.net",
            13_814_879,
            "59225971BD68CDD1199443649AA4615A9E6D684933F205AB49006A3942518F5A") { ArchiveFolder = "Spice64" },
        _ => null,
    };
}
