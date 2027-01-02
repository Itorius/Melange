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

    /// <summary>The archive that Melange can download and unpack; null when there is none to offer.</summary>
    public static SimulatorDownload? For(HostOs os, Architecture architecture) => null;
}
