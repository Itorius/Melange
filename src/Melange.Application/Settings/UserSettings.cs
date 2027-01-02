namespace Melange.Application.Settings;

/// <summary>Which theme variant the app uses.</summary>
public enum ThemePreference
{
    /// <summary>Follow the OS light or dark mode, live.</summary>
    System,
    Light,
    Dark,
}

/// <summary>Where the main window was, in device-independent pixels (position in screen pixels).</summary>
public sealed record WindowPlacement(int X, int Y, double Width, double Height, bool IsMaximized);

/// <summary>
/// Per-user settings that survive a restart: appearance, window placement, recent files, key
/// bindings and the dock layout. Stored as JSON by <see cref="SettingsStore"/>.
/// </summary>
public sealed class UserSettings
{
    public const int CurrentVersion = 1;
    public const int MaxRecentFiles = 10;
    public const double MinUiScale = 0.9;
    public const double MaxUiScale = 1.5;
    public const int DefaultPlotInterval = 250;
    public const int MinPlotInterval = 50;
    public const int MaxPlotInterval = 10_000;
    public const int DefaultPlotLimit = 512;
    public const int MinPlotLimit = 16;
    public const int MaxPlotLimit = 16_384;

    /// <summary>The file format version, for migrations.</summary>
    public int Version { get; set; } = CurrentVersion;

    public ThemePreference Theme { get; set; } = ThemePreference.System;

    /// <summary>UI scale, 0.9 to 1.5 (90 to 150 %).</summary>
    public double UiScale { get; set; } = 1.0;

    public WindowPlacement? Window { get; set; }

    /// <summary>Most recent first, at most <see cref="MaxRecentFiles"/>.</summary>
    public List<string> RecentFiles { get; set; } = [];

    /// <summary>The user's shortcut overrides: command id to gesture ("Ctrl+Shift+P"); an empty gesture unbinds.</summary>
    public Dictionary<string, string> KeyBindings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// LTspice's library folder (with <c>sym</c> and <c>cmp</c>) when it is not where LTspice keeps it; null to use
    /// the folder found with the installation.
    /// </summary>
    public string? LTspiceLibraryFolder { get; set; }

    /// <summary>The LTspice program to run when it is not where Melange looks for it; null to find it.</summary>
    public string? LTspiceExecutable { get; set; }

    /// <summary>The ngspice program to run when it is not where Melange looks for it; null to find it.</summary>
    public string? NgspiceExecutable { get; set; }

    /// <summary>The OpenVAF program, which compiles Verilog-A models, when it is not where Melange looks for it; null to find it.</summary>
    public string? OpenVafExecutable { get; set; }

    /// <summary>The C++ compiler, for blocks written in C and C++, when it is not where Melange looks for it; null to find it.</summary>
    public string? CppCompilerExecutable { get; set; }

    /// <summary>Verilator, for blocks written in Verilog, when it is not where Melange looks for it; null to find it.</summary>
    public string? VerilatorExecutable { get; set; }

    /// <summary>GHDL, for blocks written in VHDL, when it is not where Melange looks for it; null to find it.</summary>
    public string? GhdlExecutable { get; set; }

    /// <summary>SPICE model files, and folders of them, whose parts are in the library.</summary>
    public List<string> ModelLibraries { get; set; } = [];

    /// <summary>Plot a run's results while the simulator still works on it.</summary>
    public bool PlotDuringRuns { get; set; } = true;

    /// <summary>How often the plot looks for new results during a run, in milliseconds.</summary>
    public int PlotInterval { get; set; } = DefaultPlotInterval;

    /// <summary>After how many megabytes of results the plot stops following a run, which it keeps in memory.</summary>
    public int PlotLimit { get; set; } = DefaultPlotLimit;

    /// <summary>Let AI agents on this computer work in the open project.</summary>
    public bool ServesAgents { get; set; }

    /// <summary>The key agents connect with, encrypted for this Windows user; null for none yet.</summary>
    public string? AgentKey { get; set; }

    /// <summary>Look for a new version of Melange at start, and download it.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Update to beta versions too, which are pre-releases on GitHub.</summary>
    public bool GetsBetas { get; set; }

    /// <summary>The saved dock layout, opaque to everything but the workbench; null for the default.</summary>
    public string? DockLayout { get; set; }

    /// <summary>Puts <paramref name="path"/> first in <see cref="RecentFiles"/>, without duplicates.</summary>
    public void AddRecentFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = Path.GetFullPath(path);
        RecentFiles.RemoveAll(p => SamePath(p, full));
        RecentFiles.Insert(0, full);
        if (RecentFiles.Count > MaxRecentFiles)
        {
            RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        }
    }

    /// <summary>Adds a file or folder to <see cref="ModelLibraries"/>; false when it is there already, also as part of a folder.</summary>
    public bool AddModelLibrary(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        for (var folder = full; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (ModelLibraries.Exists(p => SamePath(p, folder)))
            {
                return false;
            }
        }

        ModelLibraries.Add(full);
        return true;
    }

    public bool RemoveModelLibrary(string path) => ModelLibraries.RemoveAll(p => SamePath(p, path)) > 0;

    public bool RemoveRecentFile(string path) => RecentFiles.RemoveAll(p => SamePath(p, path)) > 0;

    /// <summary>Brings values read from disk into range; returns this.</summary>
    internal UserSettings Normalize()
    {
        Version = CurrentVersion;
        if (!Enum.IsDefined(Theme))
        {
            Theme = ThemePreference.System;
        }

        UiScale = double.IsFinite(UiScale) ? Math.Clamp(UiScale, MinUiScale, MaxUiScale) : 1.0;
        PlotInterval = Math.Clamp(PlotInterval, MinPlotInterval, MaxPlotInterval);
        PlotLimit = Math.Clamp(PlotLimit, MinPlotLimit, MaxPlotLimit);
        if (Window is { } w && (!double.IsFinite(w.Width) || !double.IsFinite(w.Height) || w.Width < 100 || w.Height < 100))
        {
            Window = null;
        }

        RecentFiles = [.. (RecentFiles ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(PathComparer).Take(MaxRecentFiles)];
        ModelLibraries = [.. (ModelLibraries ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(PathComparer)];
        KeyBindings = new Dictionary<string, string>(
            (KeyBindings ?? []).Where(b => !string.IsNullOrWhiteSpace(b.Key) && b.Value is not null),
            StringComparer.Ordinal);
        return this;
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static bool SamePath(string a, string b) => PathComparer.Equals(a, b);
}
