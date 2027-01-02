using System.Runtime.InteropServices;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.CodeBlocks;

/// <summary>w64devkit, a C++ compiler for Windows in one archive, for installing it from Melange.</summary>
public static class CppDownloads
{
    /// <summary>Where w64devkit puts itself, and its folder in the archive.</summary>
    public const string InstallFolder = "w64devkit";

    /// <summary>Where to get a compiler: w64devkit's releases on Windows, and the packages for other systems.</summary>
    public static Uri Page(HostOs os) => new(os == HostOs.Windows ? "https://github.com/skeeto/w64devkit/releases" : "https://gcc.gnu.org/install/binaries.html");

    /// <summary>How to get a compiler where Melange has none to offer, in a sentence.</summary>
    public static string Advice(HostOs os) => os switch
    {
        HostOs.Linux => "Your package manager has one: sudo apt install g++ on Ubuntu and Debian, sudo dnf install gcc-c++ on Fedora.",
        HostOs.MacOS => "Apple has one: run xcode-select --install in a terminal.",
        _ => "The one it knows, w64devkit, is for Windows on x64. Install another one that makes programs for x64, such as MSYS2's, and set where it is here.",
    };

    /// <summary>
    /// The archive that Melange can download and unpack, to where <see cref="CppLocator"/> looks; null when there is none to offer. To offer a newer one,
    /// change the version, address, sizes and hash together; each release has its hash on its page.
    /// </summary>
    public static SimulatorDownload? For(HostOs os, Architecture architecture) => (os, architecture) switch
    {
        // It can unpack itself when it is run, but it is a 7z archive, and is only read as one.
        (HostOs.Windows, Architecture.X64) => new SimulatorDownload(
            CppLocator.ToolId,
            "w64devkit",
            "the w64devkit project",
            "2.12.1",
            new Uri("https://github.com/skeeto/w64devkit/releases/download/v2.12.1/w64devkit-x64-2.12.1.7z.exe"),
            "github.com",
            69_548_888,
            "4B83A2D99084CD47A63D7845CFCF6CB21423A2B941EF59F7B17D152D82E3333A") { ArchiveFolder = InstallFolder, FileDomain = "release-assets.githubusercontent.com", UnpackedBytes = 762_727_005 },
        _ => null,
    };
}
