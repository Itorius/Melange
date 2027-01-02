using Melange.Simulation.VerilogA;

namespace Melange.Simulation.CodeBlocks;

/// <summary>Finds GHDL: a user-configured path first, then the folders of PATH, then where Melange unpacks it and where it is usually put.</summary>
public static class GhdlLocator
{
    public const string ToolId = "ghdl";

    /// <summary>The folder that Melange unpacks it to, among the user's programs.</summary>
    public const string InstallFolder = "ghdl";

    public static IReadOnlyList<SimulatorInstallation> Find(HostEnvironment host, string? configuredPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var found = new List<SimulatorInstallation>();
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            Add(host.FileExists(configuredPath) ? Path.GetFullPath(configuredPath) : InFolder(host, configuredPath), CppLocator.ConfiguredSource);
        }

        foreach (var folder in host.SearchPath)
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

    private static string? InFolder(HostEnvironment host, string folder)
    {
        var program = host.Os == HostOs.Windows ? "ghdl.exe" : "ghdl";
        return new[] { folder, Path.Combine(folder, "bin") }.Select(f => Path.Combine(f, program)).FirstOrDefault(host.FileExists) is { } path ? Path.GetFullPath(path) : null;
    }

    private static IEnumerable<string> KnownFolders(HostEnvironment host) => host.Os switch
    {
        HostOs.Windows => [.. host.LocalAppData is { } local ? new[] { Path.Combine(local, "Programs", InstallFolder) } : [], .. OpenVafLocator.GccFolders(host), @"C:\ghdl", @"C:\oss-cad-suite"],
        HostOs.MacOS => ["/opt/homebrew/bin", "/usr/local/bin"],
        _ => ["/usr/local/bin", "/usr/bin"],
    };
}
