using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.Application.Commands;
using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.VerilogA;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.App.ViewModels;

/// <summary>
/// The settings, shown over the window in sections: theme and interface scale, where LTspice is, the
/// user's model libraries, keyboard shortcuts, AI agents, and updates. Every change applies at once and is saved; there is no OK button.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly CommandRegistry _registry;
    private readonly SettingsService? _settings;
    private readonly List<ShortcutRowViewModel> _all;

    /// <param name="registry">The commands whose shortcuts are edited.</param>
    /// <param name="settings">Where the choices are saved; none in tests that do not need it.</param>
    /// <param name="locate">Finds the simulator with an id that Run uses, with the settings as saved; null when there is none.</param>
    /// <param name="ltspiceSetup">Installs LTspice; none in tests that do not need it.</param>
    /// <param name="ngspiceSetup">Installs ngspice; none in tests that do not need it.</param>
    /// <param name="openVafSetup">Installs OpenVAF; none in tests that do not need it.</param>
    /// <param name="cppSetup">Installs a C++ compiler; none in tests that do not need it.</param>
    /// <param name="verilatorSetup">Installs Verilator; none in tests that do not need it.</param>
    /// <param name="ghdlSetup">Installs GHDL; none in tests that do not need it.</param>
    public SettingsViewModel(
        CommandRegistry registry,
        SettingsService? settings = null,
        Func<string, CancellationToken, Task<SimulatorInstallation?>>? locate = null,
        SimulatorSetupViewModel? ltspiceSetup = null,
        SimulatorSetupViewModel? ngspiceSetup = null,
        SimulatorSetupViewModel? openVafSetup = null,
        SimulatorSetupViewModel? cppSetup = null,
        SimulatorSetupViewModel? verilatorSetup = null,
        SimulatorSetupViewModel? ghdlSetup = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _settings = settings;
        LTspice = new SimulatorSettingsViewModel(
            "LTspice", "The LTspice program or its folder, when Melange does not find it.",
            settings, s => s.LTspiceExecutable, (s, path) => s.LTspiceExecutable = path, Locate(LTspiceBackend.SimulatorId), ltspiceSetup);
        Ngspice = new SimulatorSettingsViewModel(
            "ngspice", "The ngspice program or its folder, when Melange does not find it. For projects that are set to run on ngspice in the Simulation pane.",
            settings, s => s.NgspiceExecutable, (s, path) => s.NgspiceExecutable = path, Locate(NgspiceBackend.SimulatorId), ngspiceSetup, isOptional: true);
        OpenVaf = new SimulatorSettingsViewModel(
            "OpenVAF", "The OpenVAF program or its folder, when Melange does not find it. It compiles models written in Verilog-A, which run on ngspice.",
            settings, s => s.OpenVafExecutable, (s, path) => s.OpenVafExecutable = path, Locate(OpenVafLocator.ToolId), openVafSetup, isOptional: true);
        Cpp = new SimulatorSettingsViewModel(
            "C++ compiler", "The program g++ or clang++ or its folder, when Melange does not find it. It compiles blocks written in C and C++, which run on ngspice.",
            settings, s => s.CppCompilerExecutable, (s, path) => s.CppCompilerExecutable = path, Locate(CppLocator.ToolId), cppSetup, isOptional: true);
        Verilator = new SimulatorSettingsViewModel(
            "Verilator", "The program verilator_bin or its folder, when Melange does not find it. It turns blocks written in Verilog into C++ for the compiler above.",
            settings, s => s.VerilatorExecutable, (s, path) => s.VerilatorExecutable = path, Locate(VerilatorLocator.ToolId), verilatorSetup, isOptional: true);
        Ghdl = new SimulatorSettingsViewModel(
            "GHDL", "The GHDL program or its folder, when Melange does not find it. It turns blocks written in VHDL into Verilog for Verilator.",
            settings, s => s.GhdlExecutable, (s, path) => s.GhdlExecutable = path, Locate(GhdlLocator.ToolId), ghdlSetup, isOptional: true);

        Func<CancellationToken, Task<SimulatorInstallation?>>? Locate(string id) => locate is null ? null : token => locate(id, token);

        Theme = settings?.Current.Theme ?? ThemePreference.System;
        UiScale = settings?.Current.UiScale ?? 1.0;
        PlotDuringRuns = settings?.Current.PlotDuringRuns ?? true;
        PlotInterval = Text(settings?.Current.PlotInterval ?? UserSettings.DefaultPlotInterval);
        PlotLimit = Text(settings?.Current.PlotLimit ?? UserSettings.DefaultPlotLimit);
        _all = [.. registry.All.Select(c => new ShortcutRowViewModel(c, this))];
        Shortcuts = [.. _all];
        registry.Changed += (_, _) => Refresh();
        Refresh();
    }

    public static IReadOnlyList<ThemePreference> Themes { get; } = [ThemePreference.System, ThemePreference.Light, ThemePreference.Dark];

    public static double MinUiScale => UserSettings.MinUiScale;

    public static double MaxUiScale => UserSettings.MaxUiScale;

    [ObservableProperty]
    public partial ThemePreference Theme { get; set; }

    /// <summary>How large the interface is drawn: 1 is 100 %.</summary>
    [ObservableProperty]
    public partial double UiScale { get; set; }

    /// <summary>The size the slider shows. It becomes <see cref="UiScale"/> at once, or after a drag when the thumb is let go.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UiScalePercent))]
    public partial double ChosenUiScale { get; set; }

    /// <summary>Whether the slider is being dragged.</summary>
    [ObservableProperty]
    public partial bool IsChoosingUiScale { get; set; }

    public string UiScalePercent => $"{Math.Round(ChosenUiScale * 100):0} %";

    /// <summary>Whether the settings are shown.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    /// <summary>The sections, as listed on the left.</summary>
    public static IReadOnlyList<string> Sections { get; } = ["Appearance", "Simulators", ModelsSection, "Keyboard shortcuts", AgentsSection, UpdatesSection];

    public const string ModelsSection = "Model libraries";
    public const string UpdatesSection = "Updates";
    public const string AgentsSection = "AI agents";

    /// <summary>The section shown, one of <see cref="Sections"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAppearance), nameof(ShowsSimulators), nameof(ShowsModels), nameof(ShowsShortcuts), nameof(ShowsAgents), nameof(ShowsUpdates))]
    public partial string Section { get; set; } = Sections[0];

    public bool ShowsAppearance => Section == Sections[0];

    public bool ShowsSimulators => Section == Sections[1];

    public bool ShowsModels => Section == ModelsSection;

    public bool ShowsShortcuts => Section == Sections[3];

    public bool ShowsAgents => Section == AgentsSection;

    public bool ShowsUpdates => Section == UpdatesSection;

    /// <summary>The Model libraries section.</summary>
    public ModelLibrariesViewModel Models { get; } = new();

    /// <summary>The Updates section, given by the window; null (nothing to show) in tests that do not need it.</summary>
    [ObservableProperty]
    public partial UpdatesViewModel? Updates { get; set; }

    /// <summary>The AI agents section, given by the window; null (nothing to show) in tests that do not need it.</summary>
    [ObservableProperty]
    public partial AgentsViewModel? Agents { get; set; }

    public SimulatorSettingsViewModel LTspice { get; }

    public SimulatorSettingsViewModel Ngspice { get; }

    public SimulatorSettingsViewModel OpenVaf { get; }

    public SimulatorSettingsViewModel Cpp { get; }

    public SimulatorSettingsViewModel Verilator { get; }

    public SimulatorSettingsViewModel Ghdl { get; }

    /// <summary>Every simulator, and the compilers.</summary>
    public IReadOnlyList<SimulatorSettingsViewModel> Simulators => [LTspice, Ngspice, OpenVaf, Cpp, Verilator, Ghdl];

    /// <summary>Looks for the simulators again.</summary>
    internal Task RefreshSimulatorsAsync() => Task.WhenAll(Simulators.Select(s => s.RefreshAsync()));

    partial void OnIsOpenChanged(bool value)
    {
        foreach (var simulator in Simulators)
        {
            simulator.IsShown = value;
        }
    }

    public void Open()
    {
        IsOpen = true;
        _ = RefreshSimulatorsAsync();
    }

    /// <summary>Opens the settings at the simulators.</summary>
    public void OpenSimulators()
    {
        Section = Sections[1];
        Open();
    }

    /// <summary>Opens the settings at the model libraries.</summary>
    public void OpenModels()
    {
        Section = ModelsSection;
        Open();
    }

    /// <summary>Opens the settings at the AI agents.</summary>
    public void OpenAgents()
    {
        Section = AgentsSection;
        Open();
    }

    [RelayCommand]
    private void Close()
    {
        CancelRecording();
        IsOpen = false;
    }

    /// <summary>Shown rows: every command, or those matching <see cref="Filter"/>.</summary>
    public ObservableCollection<ShortcutRowViewModel> Shortcuts { get; }

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    /// <summary>The row waiting for a key press; null when none is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecording))]
    public partial ShortcutRowViewModel? Recording { get; private set; }

    public bool IsRecording => Recording is not null;

    /// <summary>Whether any shortcut differs from its default.</summary>
    public bool HasOverrides => _registry.Overrides.Count > 0;

    /// <summary>Plot a run's results while it goes on.</summary>
    [ObservableProperty]
    public partial bool PlotDuringRuns { get; set; } = true;

    partial void OnPlotDuringRunsChanged(bool value) => _settings?.Update(s => s.PlotDuringRuns = value);

    /// <summary>How often the plot looks for new results, in milliseconds, as typed. What is no number becomes the default.</summary>
    [ObservableProperty]
    public partial string PlotInterval { get; set; }

    partial void OnPlotIntervalChanged(string value)
    {
        var number = Number(value, UserSettings.DefaultPlotInterval, UserSettings.MinPlotInterval, UserSettings.MaxPlotInterval);
        PlotInterval = Text(number);
        _settings?.Update(s => s.PlotInterval = number);
    }

    /// <summary>After how many megabytes of results the plot stops following a run, as typed. What is no number becomes the default.</summary>
    [ObservableProperty]
    public partial string PlotLimit { get; set; }

    partial void OnPlotLimitChanged(string value)
    {
        var number = Number(value, UserSettings.DefaultPlotLimit, UserSettings.MinPlotLimit, UserSettings.MaxPlotLimit);
        PlotLimit = Text(number);
        _settings?.Update(s => s.PlotLimit = number);
    }

    public static string PlotIntervalHint { get; } = $"{UserSettings.MinPlotInterval} to {UserSettings.MaxPlotInterval} ms, {UserSettings.DefaultPlotInterval} unless changed";

    public static string PlotLimitHint { get; } = $"{UserSettings.MinPlotLimit} to {UserSettings.MaxPlotLimit} MB, {UserSettings.DefaultPlotLimit} unless changed";

    private static int Number(string? text, int otherwise, int min, int max) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? (int)Math.Clamp(Math.Round(number), min, max)
            : otherwise;

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    partial void OnThemeChanged(ThemePreference value) => _settings?.Update(s => s.Theme = value);

    partial void OnUiScaleChanged(double value)
    {
        var clamped = Math.Clamp(Math.Round(value, 2), MinUiScale, MaxUiScale);
        if (clamped != value)
        {
            UiScale = clamped;
            return;
        }

        ChosenUiScale = value;
        _settings?.Update(s => s.UiScale = value);
    }

    partial void OnChosenUiScaleChanged(double value) => ApplyChosenUiScale();

    partial void OnIsChoosingUiScaleChanged(bool value) => ApplyChosenUiScale();

    private void ApplyChosenUiScale()
    {
        if (!IsChoosingUiScale)
        {
            UiScale = ChosenUiScale;
        }
    }

    partial void OnFilterChanged(string value)
    {
        Shortcuts.Clear();
        foreach (var row in _all.Where(r => r.Matches(value)))
        {
            Shortcuts.Add(row);
        }
    }

    /// <summary>Waits for the next key press to become <paramref name="row"/>'s shortcut.</summary>
    [RelayCommand]
    private void StartRecording(ShortcutRowViewModel row)
    {
        Recording = row;
        Refresh();
    }

    [RelayCommand]
    private void CancelRecording()
    {
        Recording = null;
        Refresh();
    }

    /// <summary>
    /// Binds the recorded key to the row being recorded. Returns false, recording on, for a key
    /// that cannot be a shortcut (a modifier on its own, say).
    /// </summary>
    public bool Record(string? shortcut)
    {
        if (Recording is not { } row || Shortcut.Normalize(shortcut) is null)
        {
            return false;
        }

        Recording = null;
        _registry.SetShortcut(row.Id, shortcut);
        Refresh();
        return true;
    }

    [RelayCommand]
    private void ResetShortcut(ShortcutRowViewModel row) => _registry.ResetShortcut(row.Id);

    [RelayCommand]
    private void ClearShortcut(ShortcutRowViewModel row) => _registry.SetShortcut(row.Id, null);

    [RelayCommand]
    private void ResetAllShortcuts()
    {
        foreach (var id in _registry.Overrides.Keys.ToList())
        {
            _registry.ResetShortcut(id);
        }
    }

    private void Refresh()
    {
        var conflicts = _registry.Conflicts();
        foreach (var row in _all)
        {
            var shortcuts = _registry.ShortcutsFor(row.Id);
            var clashes = conflicts.Where(c => shortcuts.Contains(c.Shortcut))
                .SelectMany(c => c.CommandIds).Where(id => id != row.Id).Distinct()
                .Select(id => _registry.Find(id)?.Title ?? id).ToList();
            row.Update(
                display: shortcuts.Count == 0 ? _registry.Find(row.Id)?.ViewKey is { } key ? $"{Gestures.Display(key)} on the sheet" : "Not set" : string.Join("  ·  ", shortcuts.Select(Gestures.Display)),
                isSet: shortcuts.Count > 0,
                isOverridden: _registry.Overrides.ContainsKey(row.Id),
                conflict: clashes.Count == 0 ? null : $"Also used by {string.Join(", ", clashes)}",
                isRecording: Recording == row);
        }

        OnPropertyChanged(nameof(HasOverrides));
    }
}

/// <summary>One command on the settings page, with its shortcut.</summary>
public sealed partial class ShortcutRowViewModel : ObservableObject
{
    private readonly CommandInfo _command;

    internal ShortcutRowViewModel(CommandInfo command, SettingsViewModel page)
    {
        _command = command;
        Page = page;
    }

    public SettingsViewModel Page { get; }

    public string Id => _command.Id;

    public string Title => _command.Title;

    public string Category => _command.Category;

    [ObservableProperty]
    public partial string ShortcutText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSet { get; private set; }

    /// <summary>Whether the user changed it from the default.</summary>
    [ObservableProperty]
    public partial bool IsOverridden { get; private set; }

    /// <summary>The other commands with the same shortcut; null when there are none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflict))]
    public partial string? Conflict { get; private set; }

    public bool HasConflict => Conflict is not null;

    [ObservableProperty]
    public partial bool IsRecording { get; private set; }

    internal bool Matches(string filter) =>
        string.IsNullOrWhiteSpace(filter)
        || Title.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)
        || Category.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)
        || ShortcutText.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase);

    internal void Update(string display, bool isSet, bool isOverridden, string? conflict, bool isRecording)
    {
        ShortcutText = isRecording ? "Press a key…" : display;
        IsSet = isSet;
        IsOverridden = isOverridden;
        Conflict = conflict;
        IsRecording = isRecording;
    }
}
