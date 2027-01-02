using Melange.Simulation.VerilogA;

namespace Melange.Simulation.CodeBlocks;

/// <summary>
/// Finds Verilator: a user-configured path first, then the folders of PATH, then where Melange unpacks it and where it is usually put. What is called
/// <c>verilator</c> is a Perl script, so its program <c>verilator_bin</c> is looked for.
/// </summary>
public static class VerilatorLocator
{
    public const string ToolId = "verilator";

    /// <summary>The folder that Melange unpacks it to, among the user's programs.</summary>
    public const string InstallFolder = "verilator";

    /// <summary>A file of the library that what Verilator writes needs, in its folder.</summary>
    private static readonly string Library = Path.Combine("include", "verilated.h");

    public static IReadOnlyList<SimulatorInstallation> Find(HostEnvironment host, string? configuredPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var found = new List<SimulatorInstallation>();
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            // Of a file, only its folder counts, as the user can have picked the script.
            Add(host.FileExists(configuredPath) ? Path.GetDirectoryName(configuredPath)! : configuredPath, CppLocator.ConfiguredSource);
        }

        foreach (var folder in host.SearchPath)
        {
            Add(folder, "PATH");
        }

        foreach (var folder in KnownFolders(host))
        {
            Add(folder, "known location");
        }

        return found;

        void Add(string folder, string source)
        {
            if (InFolder(host, folder) is { } executable && !found.Exists(f => f.Executable.Equals(executable, host.Os == HostOs.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            {
                found.Add(new SimulatorInstallation(ToolId, executable, null, source));
            }
        }
    }

    /// <summary>
    /// The folder with the library of a Verilator (<c>VERILATOR_ROOT</c>): around the one of the program, or where packages put it. Null when it is in
    /// neither, and only the program knows. Without backslashes: of a path that has only those, Verilator cannot read one with a space.
    /// </summary>
    public static string? RootOf(HostEnvironment host, string executable)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (Path.GetDirectoryName(Path.GetDirectoryName(executable)) is not { } around)
        {
            return null;
        }

        var root = new[] { around, Path.Combine(around, "share", "verilator") }.FirstOrDefault(f => host.FileExists(Path.Combine(f, Library)));
        return host.Os == HostOs.Windows ? root?.Replace('\\', '/') : root;
    }

    private static string? InFolder(HostEnvironment host, string folder)
    {
        var program = host.Os == HostOs.Windows ? "verilator_bin.exe" : "verilator_bin";
        return new[] { folder, Path.Combine(folder, "bin"), Path.Combine(folder, "..", "share", "verilator", "bin") }
            .Select(f => Path.Combine(f, program)).FirstOrDefault(host.FileExists) is { } path ? Path.GetFullPath(path) : null;
    }

    private static IEnumerable<string> KnownFolders(HostEnvironment host) => host.Os switch
    {
        HostOs.Windows => [.. host.LocalAppData is { } local ? new[] { Path.Combine(local, "Programs", InstallFolder) } : [], .. OpenVafLocator.GccFolders(host), @"C:\oss-cad-suite\bin"],
        HostOs.MacOS => ["/opt/homebrew/bin", "/usr/local/bin"],
        _ => ["/usr/local/bin", "/usr/bin"],
    };
}
