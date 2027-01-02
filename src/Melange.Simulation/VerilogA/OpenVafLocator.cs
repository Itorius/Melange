namespace Melange.Simulation.VerilogA;

/// <summary>
/// Finds OpenVAF, the compiler for Verilog-A models: a user-configured path first, then the folders of PATH, then where Melange unpacks it and
/// where it is usually put.
/// </summary>
public static class OpenVafLocator
{
    public const string ToolId = "openvaf";

    /// <summary>Where Melange puts it among the user's programs.</summary>
    public const string InstallFolder = "OpenVAF";

    public static IReadOnlyList<SimulatorInstallation> Find(HostEnvironment host, string? configuredPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var found = new List<SimulatorInstallation>();
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            Add(host.DirectoryExists(configuredPath) ? InFolder(host, configuredPath) ?? InFolder(host, Path.Combine(configuredPath, "bin")) : host.FileExists(configuredPath) ? configuredPath : null, "user setting");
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

    /// <summary>
    /// A gcc for Windows, which can link a model where Visual Studio is missing; null when there is none. It is looked
    /// for in its usual packages, w64devkit and MSYS2, and in CLion, which brings one along.
    /// </summary>
    public static string? FindGcc(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.Os != HostOs.Windows ? null : host.SearchPath.Concat(GccFolders(host)).Select(f => Path.Combine(f, "gcc.exe")).FirstOrDefault(host.FileExists);
    }

    /// <summary>The folders where the packages with a gcc for Windows usually have it.</summary>
    internal static IEnumerable<string> GccFolders(HostEnvironment host) =>
        new[] { @"C:\", host.LocalAppData is { } local ? Path.Combine(local, "Programs") : null, host.ProgramFiles, host.Home }.OfType<string>().Select(f => Path.Combine(f, "w64devkit", "bin"))
            .Concat([@"C:\msys64\ucrt64\bin", @"C:\msys64\mingw64\bin"])
            .Concat(host.LocalAppData is { } data ? [Path.Combine(data, "Programs", "CLion", "bin", "mingw", "bin")] : []);

    // OpenVAF-Reloaded, which is still worked on, before the original.
    private static string? InFolder(HostEnvironment host, string folder) =>
        (host.Os == HostOs.Windows ? new[] { "openvaf-r.exe", "openvaf.exe" } : ["openvaf-r", "openvaf"]).Select(p => Path.Combine(folder, p)).FirstOrDefault(host.FileExists);

    private static IEnumerable<string> KnownFolders(HostEnvironment host) => host.Os switch
    {
        HostOs.Windows => new[] { host.LocalAppData is { } local ? Path.Combine(local, "Programs") : null, host.ProgramFiles, @"C:\" }.OfType<string>().Select(f => Path.Combine(f, InstallFolder)),
        HostOs.MacOS => ["/opt/homebrew/bin", "/usr/local/bin", .. InHome(host)],
        _ => ["/usr/local/bin", "/usr/bin", .. InHome(host)],
    };

    private static IEnumerable<string> InHome(HostEnvironment host) =>
        host.Home is { } home ? [Path.Combine(home, ".local", "bin"), Path.Combine(home, "bin"), Path.Combine(home, ".cargo", "bin")] : [];
}
