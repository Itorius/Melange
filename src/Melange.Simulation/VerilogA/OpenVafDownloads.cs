using System.Runtime.InteropServices;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.VerilogA;

/// <summary>The builds of OpenVAF-Reloaded, for installing it from Melange. It is under the GPL, so it stays a program of its own that the user gets from its makers.</summary>
public static class OpenVafDownloads
{
    /// <summary>The page with its builds for Windows and Linux.</summary>
    public static Uri Page { get; } = new("https://fides.fe.uni-lj.si/openvaf/download/");

    /// <summary>
    /// The build that Melange can download and unpack, to where <see cref="OpenVafLocator"/> looks; null when there is none to offer. It is the last one for
    /// OSDI 0.4, as the newer ones are for 0.5, which the ngspice that Melange installs can't load. Change both together.
    /// </summary>
    public static SimulatorDownload? For(HostOs os, Architecture architecture) => (os, architecture) switch
    {
        (HostOs.Windows, Architecture.X64) => new SimulatorDownload(
            OpenVafLocator.ToolId,
            "OpenVAF",
            "the OpenVAF-Reloaded project",
            "0.4-153",
            new Uri("https://fides.fe.uni-lj.si/openvaf/download/openvaf-reloaded-osdi_0.4-153-g2e066436-win_x64.zip"),
            "fides.fe.uni-lj.si",
            16_483_318,
            "52252FA127218C30327B762343AA8CE4DE986AB2848D47AECFB0C3497D609811") { ArchiveFolder = OpenVafLocator.InstallFolder, IsArchiveWithoutFolder = true },
        _ => null,
    };
}
