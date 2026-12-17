using Melange.Simulation;

namespace Melange.Simulators.LTspice;

/// <summary>
/// Finds LTspice installations: a user-configured path first, then the known locations of
/// LTspice 24 and later (per-user and system-wide), LTspice XVII, and the macOS app bundle.
/// Linux (Wine) comes with simulator provisioning (M5).
/// </summary>
public static class LTspiceLocator
{
    public const string ConfiguredSource = "user setting";
    public const string KnownLocationSource = "known location";

    public static IReadOnlyList<SimulatorInstallation> Find(HostEnvironment host, string? configuredPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var found = new List<SimulatorInstallation>();
        var seen = new HashSet<string>(host.Os == HostOs.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        void Add(string? executable, string source)
        {
            if (executable is null || !host.FileExists(executable) || !seen.Add(executable))
            {
                return;
            }

            found.Add(new SimulatorInstallation(LTspiceBackend.SimulatorId, executable, host.ReadVersion(executable), source, LibraryFolder(host, executable)));
        }

        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            // A configured folder (or macOS app bundle) means the program inside it.
            var executable = configuredPath;
            if (host.DirectoryExists(configuredPath))
            {
                var inside = configuredPath.TrimEnd('/', '\\').EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                    ? [Path.Combine(configuredPath, "Contents", "MacOS", "LTspice")]
                    : Candidates(host).Select(c => Path.Combine(configuredPath, Path.GetFileName(c)));
                executable = inside.FirstOrDefault(host.FileExists);
            }

            Add(executable, ConfiguredSource);
        }

        foreach (var candidate in Candidates(host))
        {
            Add(candidate, KnownLocationSource);
        }

        return found;
    }

    /// <summary>Where LTspice is installed by default, newest layout first.</summary>
    public static IEnumerable<string> Candidates(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        switch (host.Os)
        {
            case HostOs.Windows:
                if (host.LocalAppData is { } local)
                {
                    yield return Path.Combine(local, "Programs", "ADI", "LTspice", "LTspice.exe");
                }

                if (host.ProgramFiles is { } programFiles)
                {
                    yield return Path.Combine(programFiles, "ADI", "LTspice", "LTspice.exe");
                    yield return Path.Combine(programFiles, "LTC", "LTspiceXVII", "XVIIx64.exe");
                }

                if (host.ProgramFilesX86 is { } programFilesX86)
                {
                    yield return Path.Combine(programFilesX86, "LTC", "LTspiceXVII", "XVIIx86.exe");
                }

                break;
            case HostOs.MacOS:
                yield return "/Applications/LTspice.app/Contents/MacOS/LTspice";
                if (host.Home is { } home)
                {
                    yield return Path.Combine(home, "Applications", "LTspice.app", "Contents", "MacOS", "LTspice");
                }

                break;
        }
    }

    /// <summary>The component library: under local app data for LTspice 24+, under Documents for XVII.</summary>
    private static string? LibraryFolder(HostEnvironment host, string executable)
    {
        var candidates = host.Os switch
        {
            HostOs.Windows when executable.Contains("LTspiceXVII", StringComparison.OrdinalIgnoreCase) =>
                [host.Documents is null ? null : Path.Combine(host.Documents, "LTspiceXVII", "lib")],
            HostOs.Windows => [host.LocalAppData is null ? null : Path.Combine(host.LocalAppData, "LTspice", "lib")],
            HostOs.MacOS => new[] { host.Home is null ? null : Path.Combine(host.Home, "Library", "Application Support", "LTspice", "lib") },
            _ => [],
        };

        return candidates.FirstOrDefault(c => c is not null && host.DirectoryExists(c));
    }
}
