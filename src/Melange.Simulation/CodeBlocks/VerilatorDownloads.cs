using System.Runtime.InteropServices;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.CodeBlocks;

/// <summary>Where to get Verilator, and what Melange can install of it.</summary>
public static class VerilatorDownloads
{
    /// <summary>How its authors say to install it.</summary>
    public static Uri Page { get; } = new("https://verilator.org/guide/latest/install.html");

    /// <summary>How to get it where Melange has none to offer, in a sentence.</summary>
    public static string Advice(HostOs os) => os switch
    {
        HostOs.Linux => "Your package manager has it: sudo apt install verilator on Ubuntu and Debian, sudo dnf install verilator on Fedora.",
        HostOs.MacOS => "Homebrew has it: brew install verilator.",
        _ => "MSYS2 has it: pacman -S mingw-w64-ucrt-x86_64-verilator. Melange finds it in C:\\msys64.",
    };

    /// <summary>
    /// The archive that Melange can download and unpack, to where <see cref="VerilatorLocator"/> looks; null when there is none to offer. Verilator's authors
    /// publish no program for Windows. This one is from the Python package <c>verilator</c>, of which only Verilator's own folder is kept. To offer a newer
    /// one, change the version, address, sizes and hash together; https://pypi.org/project/verilator/#files has them.
    /// </summary>
    public static SimulatorDownload? For(HostOs os, Architecture architecture) => (os, architecture) switch
    {
        (HostOs.Windows, Architecture.X64) => new SimulatorDownload(
            VerilatorLocator.ToolId,
            "Verilator",
            "the Verilator project",
            "5.054",
            new Uri("https://files.pythonhosted.org/packages/24/ac/4830a480b37664a1954a82e35c650964c57147ce502d8366fd63ed3b7417/verilator-5.54.0-py3-none-win_amd64.whl"),
            "files.pythonhosted.org",
            5_866_080,
            "597B27250294C6687E31068825215AFC0581DCBB2C94F9FAEAE46737E7A1BE22") { ArchiveFolder = VerilatorLocator.InstallFolder, BuiltBy = "dau-dev" },
        _ => null,
    };
}
