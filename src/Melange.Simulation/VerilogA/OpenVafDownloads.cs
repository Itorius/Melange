using System.Runtime.InteropServices;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.VerilogA;

/// <summary>The builds of OpenVAF-Reloaded, for installing it from Melange. It is under the GPL, so it stays a program of its own that the user gets from its makers.</summary>
public static class OpenVafDownloads
{
    /// <summary>The page with its builds for Windows and Linux.</summary>
    public static Uri Page { get; } = new("https://fides.fe.uni-lj.si/openvaf/download/");

    /// <summary>The build that Melange can download and unpack, to where <see cref="OpenVafLocator"/> looks; null when there is none to offer.</summary>
    public static SimulatorDownload? For(HostOs os, Architecture architecture) => null;
}
