using Melange.Simulation;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// Finds ngspice: a user-configured path first, then the folders of PATH, then where its installers and package managers put it.
/// On Windows that is the console program, because the other one opens a window.
/// </summary>
public static class NgspiceLocator
{
    public const string ConfiguredSource = "user setting";
    public const string PathSource = "PATH";
    public const string KnownLocationSource = "known location";

    public static IReadOnlyList<SimulatorInstallation> Find(HostEnvironment host, string? configuredPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var found = new List<SimulatorInstallation>();
        var seen = new HashSet<string>(host.Os == HostOs.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            Add(Configured(host, configuredPath), ConfiguredSource);
        }

        foreach (var folder in host.SearchPath)
        {
            Add(InFolder(host, folder), PathSource);
        }

        foreach (var folder in KnownFolders(host))
        {
            Add(InFolder(host, folder), KnownLocationSource);
        }

        return found;

        void Add(string? executable, string source)
        {
            if (executable is not null && seen.Add(executable))
            {
                found.Add(new SimulatorInstallation(NgspiceBackend.SimulatorId, executable, host.ReadVersion(executable), source));
            }
        }
    }

    /// <summary>A configured folder means the program inside it; the Windows program with a window means its console sibling.</summary>
    private static string? Configured(HostEnvironment host, string path)
    {
        if (host.DirectoryExists(path))
        {
            return new[] { path, Path.Combine(path, "bin"), Path.Combine(path, "Spice64", "bin") }.Select(f => InFolder(host, f)).FirstOrDefault(f => f is not null);
        }

        if (!host.FileExists(path))
        {
            return null;
        }

        return host.Os == HostOs.Windows && Path.GetFileName(path).Equals("ngspice.exe", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(path) is { } folder
            ? InFolder(host, folder)
            : path;
    }

    private static string? InFolder(HostEnvironment host, string folder) =>
        Programs(host.Os).Select(p => Path.Combine(folder, p)).FirstOrDefault(host.FileExists);

    private static string[] Programs(HostOs os) => os == HostOs.Windows ? ["ngspice_con.exe", "ngspice.exe"] : ["ngspice"];

    private static IEnumerable<string> KnownFolders(HostEnvironment host) => host.Os switch
    {
        // Unpacking its archive to C:\ is what ngspice's manual says to do.
        HostOs.Windows => new[] { @"C:\", host.ProgramFiles, host.LocalAppData is { } local ? Path.Combine(local, "Programs") : null }
            .OfType<string>().Select(f => Path.Combine(f, "Spice64", "bin")),
        HostOs.MacOS => ["/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin"],
        _ => ["/usr/bin", "/usr/local/bin"],
    };
}
