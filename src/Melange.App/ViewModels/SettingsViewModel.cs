using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.Application.Commands;
using Melange.Application.Settings;

namespace Melange.App.ViewModels;

/// <summary>
/// The settings, shown over the window in sections: theme and interface scale, where LTspice is, keyboard
/// shortcuts, and updates. Every change applies at once and is saved; there is no OK button.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly CommandRegistry _registry;
    private readonly SettingsService? _settings;
    private readonly List<ShortcutRowViewModel> _all;

    /// <param name="registry">The commands whose shortcuts are edited.</param>
    /// <param name="settings">Where the choices are saved; none in tests that do not need it.</param>
    public SettingsViewModel(CommandRegistry registry, SettingsService? settings = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _settings = settings;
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
    public static IReadOnlyList<string> Sections { get; } = ["Appearance", "Simulators", "Keyboard shortcuts", "Updates"];

    /// <summary>The section shown, one of <see cref="Sections"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAppearance), nameof(ShowsSimulators), nameof(ShowsShortcuts), nameof(ShowsUpdates))]
    public partial string Section { get; set; } = Sections[0];

    public bool ShowsAppearance => Section == Sections[0];

    public bool ShowsSimulators => Section == Sections[1];

    public bool ShowsShortcuts => Section == Sections[2];

    public bool ShowsUpdates => Section == Sections[3];

    /// <summary>The Updates section, given by the window; null (nothing to show) in tests that do not need it.</summary>
    [ObservableProperty]
    public partial UpdatesViewModel? Updates { get; set; }

    public void Open() => IsOpen = true;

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

    partial void OnLTspiceExecutableChanged(string value) =>
        _settings?.Update(s => s.LTspiceExecutable = string.IsNullOrWhiteSpace(value) ? null : value.Trim());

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
