using System.Diagnostics;

namespace Melange.Simulation;

public enum HostOs
{
    Windows,
    MacOS,
    Linux,
}

/// <summary>
/// What detection may look at on this machine. Tests pass a fake one so detection logic can be
/// checked without the simulator installed.
/// </summary>
/// <param name="Os">The operating system.</param>
/// <param name="FileExists">Whether a file exists.</param>
/// <param name="DirectoryExists">Whether a folder exists.</param>
/// <param name="LocalAppData">%LOCALAPPDATA% on Windows.</param>
/// <param name="ProgramFiles">%ProgramFiles% on Windows.</param>
/// <param name="ProgramFilesX86">%ProgramFiles(x86)% on Windows.</param>
/// <param name="Home">The user's home folder.</param>
/// <param name="Documents">The user's documents folder.</param>
/// <param name="ReadVersion">Reads a program's version, or null.</param>
public sealed record HostEnvironment(
    HostOs Os,
    Func<string, bool> FileExists,
    Func<string, bool> DirectoryExists,
    string? LocalAppData,
    string? ProgramFiles,
    string? ProgramFilesX86,
    string? Home,
    string? Documents,
    Func<string, string?> ReadVersion)
{
    public static HostEnvironment Current { get; } = new(
        OperatingSystem.IsWindows() ? HostOs.Windows : OperatingSystem.IsMacOS() ? HostOs.MacOS : HostOs.Linux,
        File.Exists,
        Directory.Exists,
        Folder(Environment.SpecialFolder.LocalApplicationData),
        Folder(Environment.SpecialFolder.ProgramFiles),
        Folder(Environment.SpecialFolder.ProgramFilesX86),
        Folder(Environment.SpecialFolder.UserProfile),
        Folder(Environment.SpecialFolder.MyDocuments),
        FileVersion)
    {
        SearchPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    };

    /// <summary>The folders of PATH, where programs are looked for by name.</summary>
    public IReadOnlyList<string> SearchPath { get; init; } = [];

    private static string? Folder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder) is { Length: > 0 } path ? path : null;

    private static string? FileVersion(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var info = FileVersionInfo.GetVersionInfo(path);
        return new[] { info.ProductVersion, info.FileVersion }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    }
}
