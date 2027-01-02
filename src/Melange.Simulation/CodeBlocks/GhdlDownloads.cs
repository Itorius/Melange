using System.Runtime.InteropServices;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.CodeBlocks;

/// <summary>Where to get GHDL, and what Melange can install of it.</summary>
public static class GhdlDownloads
{
    /// <summary>Where its authors publish it.</summary>
    public static Uri Page { get; } = new("https://github.com/ghdl/ghdl/releases");

    /// <summary>How to get it where Melange has none to offer, in a sentence.</summary>
    public static string Advice(HostOs os) => os switch
    {
        HostOs.Linux => "Your package manager has it: sudo apt install ghdl on Ubuntu and Debian, sudo dnf install ghdl on Fedora.",
        HostOs.MacOS => "Download the build for your Mac from its page, unpack it, and set its folder here.",
        _ => "MSYS2 has it: pacman -S mingw-w64-ucrt-x86_64-ghdl-mcode. Melange finds it in C:\\msys64.",
    };

    /// <summary>
    /// The archive that Melange can download and unpack, to where <see cref="GhdlLocator"/> looks; null when there is none to offer. Of the builds for
    /// Windows, this one needs no compiler of its own (mcode) and only the C library that Windows has (UCRT). To offer a newer one, change the version,
    /// address, sizes and hash together; <see cref="Page"/> has them.
    /// </summary>
    public static SimulatorDownload? For(HostOs os, Architecture architecture) => (os, architecture) switch
    {
        (HostOs.Windows, Architecture.X64) => new SimulatorDownload(
            GhdlLocator.ToolId,
            "GHDL",
            "the GHDL project",
            "6.1.0",
            new Uri("https://github.com/ghdl/ghdl/releases/download/v6.1.0/ghdl-mcode-6.1.0-ucrt64.zip"),
            "github.com",
            23_753_950,
            "EE092493CA1BB9C2B1B87FE125F181670E45BCEEDE0ED557851E587952258C43")
        {
            ArchiveFolder = GhdlLocator.InstallFolder,
            IsArchiveWithoutFolder = true,
            Licence = "GNU General Public License, version 2 or later",
            FileDomain = "release-assets.githubusercontent.com",
        },
        _ => null,
    };
}
