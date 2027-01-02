using Melange.Simulation.VerilogA;

namespace Melange.Simulation.CodeBlocks;

/// <summary>
/// Finds a C++ compiler, g++ or clang++: a user-configured path first, then the folders of PATH, then where Melange unpacks it and where it is usually
/// put. Whether it works is for <see cref="CppCompiler"/> to say.
/// </summary>
public static class CppLocator
{
    public const string ToolId = "cpp";

    /// <summary>How a location from the settings is called, as with the simulators.</summary>
    public const string ConfiguredSource = "user setting";

    public static IReadOnlyList<SimulatorInstallation> Find(HostEnvironment host, string? configuredPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var found = new List<SimulatorInstallation>();
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            Add(host.DirectoryExists(configuredPath) ? InFolder(host, configuredPath) ?? InFolder(host, Path.Combine(configuredPath, "bin")) : host.FileExists(configuredPath) ? configuredPath : null, ConfiguredSource);
        }

        // The compilers of macOS in /usr/bin are there before they are installed, and then only open a window that offers it.
        foreach (var folder in host.SearchPath.Where(f => host.Os != HostOs.MacOS || f.TrimEnd('/') != "/usr/bin"))
        {
            Add(InFolder(host, folder), "PATH");
        }

        foreach (var folder in KnownFolders(host))
        {
            Add(InFolder(host, folder), "known location");
        }

        return found;

        void Add(string? executable, string source)
        {
            if (executable is not null && !found.Exists(f => f.Executable.Equals(executable, host.Os == HostOs.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            {
                found.Add(new SimulatorInstallation(ToolId, executable, null, source));
            }
        }
    }

    private static string? InFolder(HostEnvironment host, string folder) =>
        (host.Os == HostOs.Windows ? new[] { "g++.exe", "clang++.exe" } : ["g++", "clang++"]).Select(p => Path.Combine(folder, p)).FirstOrDefault(host.FileExists);

    private static IEnumerable<string> KnownFolders(HostEnvironment host) => host.Os switch
    {
        HostOs.Windows => OpenVafLocator.GccFolders(host),
        HostOs.MacOS => ["/Library/Developer/CommandLineTools/usr/bin", "/Applications/Xcode.app/Contents/Developer/Toolchains/XcodeDefault.xctoolchain/usr/bin"],
        _ => ["/usr/local/bin", "/usr/bin"],
    };
}
