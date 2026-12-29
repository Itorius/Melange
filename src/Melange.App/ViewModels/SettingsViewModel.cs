using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.Application.Commands;
using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulators.LTspice;

namespace Melange.App.ViewModels;

/// <summary>
/// The settings, shown over the window in sections: theme and interface scale, where LTspice is, the
/// user's model libraries, keyboard shortcuts, AI agents, and updates. Every change applies at once and is saved; there is no OK button.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly CommandRegistry _registry;
    private readonly SettingsService? _settings;
    private readonly Func<CancellationToken, Task<SimulatorInstallation?>>? _locate;
    private readonly List<ShortcutRowViewModel> _all;
    private int _search;

    /// <param name="registry">The commands whose shortcuts are edited.</param>
    /// <param name="settings">Where the choices are saved; none in tests that do not need it.</param>
    /// <param name="locate">Finds the LTspice that Run uses, with the settings as saved; null when there is none.</param>
    /// <param name="ltspiceSetup">Installs LTspice; none in tests that do not need it.</param>
    public SettingsViewModel(
        CommandRegistry registry,
        SettingsService? settings = null,
        Func<CancellationToken, Task<SimulatorInstallation?>>? locate = null,
        LTspiceSetupViewModel? ltspiceSetup = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _settings = settings;
        _locate = locate;
        LTspiceSetup = ltspiceSetup;
        if (ltspiceSetup is not null)
        {
            ltspiceSetup.Refresh = RefreshLTspiceAsync;
        }

        Theme = settings?.Current.Theme ?? ThemePreference.System;
        UiScale = settings?.Current.UiScale ?? 1.0;
        LTspiceExecutable = settings?.Current.LTspiceExecutable ?? string.Empty;
        PlotDuringRuns = settings?.Current.PlotDuringRuns ?? true;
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

    /// <summary>Installing LTspice, offered while it is not found.</summary>
    public LTspiceSetupViewModel? LTspiceSetup { get; }

    public void Open()
    {
        IsOpen = true;
        _ = RefreshLTspiceAsync();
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

    /// <summary>Where LTspice is, when Melange does not find it: the program or its folder; empty to find it.</summary>
    [ObservableProperty]
    public partial string LTspiceExecutable { get; set; } = string.Empty;

    partial void OnLTspiceExecutableChanged(string value)
    {
        _settings?.Update(s => s.LTspiceExecutable = string.IsNullOrWhiteSpace(value) ? null : value.Trim());
        if (IsOpen)
        {
            _ = RefreshLTspiceAsync();
        }
    }

    /// <summary>What looking for LTspice came to, in a sentence; null until it is known.</summary>
    [ObservableProperty]
    public partial string? LTspiceStatus { get; private set; }

    /// <summary>The LTspice program Run uses; null when there is none.</summary>
    [ObservableProperty]
    public partial string? LTspiceLocation { get; private set; }

    /// <summary>Whether LTspice is missing, or not where <see cref="LTspiceExecutable"/> says.</summary>
    [ObservableProperty]
    public partial bool HasLTspiceProblem { get; private set; }

    /// <summary>Looks for LTspice again and shows where it is. Of searches that overlap, the last one started counts.</summary>
    internal async Task RefreshLTspiceAsync()
    {
        if (_locate is null)
        {
            return;
        }

        var search = ++_search;
        var found = await _locate(CancellationToken.None).ConfigureAwait(true);
        if (search != _search)
        {
            return;
        }

        var isConfigured = !string.IsNullOrWhiteSpace(LTspiceExecutable);
        var isElsewhere = isConfigured && found is not null && found.Source != LTspiceLocator.ConfiguredSource;
        var name = found?.Version is { } version ? $"LTspice {version}" : "LTspice";
        LTspiceLocation = found?.Executable;
        if (LTspiceSetup is not null)
        {
            LTspiceSetup.IsMissing = found is null;
        }

        HasLTspiceProblem = found is null || isElsewhere;
        LTspiceStatus = found switch
        {
            null when isConfigured => "LTspice is not at this location, and was not found elsewhere.",
            null => "LTspice was not found. Enter where it is above.",
            _ when isElsewhere => $"LTspice is not at this location. Using {name}, found at:",
            _ when isConfigured => $"Using {name} at:",
            _ => $"Found {name} at:",
        };
    }

    /// <summary>Plot a run's results while it goes on.</summary>
    [ObservableProperty]
    public partial bool PlotDuringRuns { get; set; } = true;

    partial void OnPlotDuringRunsChanged(bool value) => _settings?.Update(s => s.PlotDuringRuns = value);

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
