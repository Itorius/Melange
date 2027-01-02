using CommunityToolkit.Mvvm.ComponentModel;
using Melange.App.Services;
using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulators.LTspice;

namespace Melange.App.ViewModels;

/// <summary>One simulator in the settings: where it is, found or entered, and installing it.</summary>
public sealed partial class SimulatorSettingsViewModel : ObservableObject
{
    /// <summary>How the locators call a location that comes from the settings.</summary>
    private const string ConfiguredSource = LTspiceLocator.ConfiguredSource;

    private readonly SettingsService? _settings;
    private readonly Action<UserSettings, string?> _save;
    private readonly Func<CancellationToken, Task<SimulatorInstallation?>>? _locate;
    private readonly bool _isOptional;
    private int _search;

    /// <param name="name">The simulator's name.</param>
    /// <param name="description">What the location is for, in a sentence.</param>
    /// <param name="settings">Where the location is saved; none in tests that do not need it.</param>
    /// <param name="read">The location in the settings.</param>
    /// <param name="save">Puts the location in the settings.</param>
    /// <param name="locate">Finds the program that Run uses, with the settings as saved; null when there is none.</param>
    /// <param name="setup">Installs it; none in tests that do not need it.</param>
    /// <param name="isOptional">Whether it is no problem when it is missing.</param>
    public SimulatorSettingsViewModel(
        string name,
        string description,
        SettingsService? settings,
        Func<UserSettings, string?> read,
        Action<UserSettings, string?> save,
        Func<CancellationToken, Task<SimulatorInstallation?>>? locate,
        SimulatorSetupViewModel? setup,
        bool isOptional = false)
    {
        ArgumentNullException.ThrowIfNull(read);
        Name = name;
        Description = description;
        _save = save ?? throw new ArgumentNullException(nameof(save));
        _locate = locate;
        _isOptional = isOptional;
        Setup = setup;
        if (setup is not null)
        {
            setup.Refresh = RefreshAsync;
        }

        Executable = (settings is null ? null : read(settings.Current)) ?? string.Empty;
        _settings = settings;
    }

    public string Name { get; }

    public string Description { get; }

    /// <summary>Installing it, offered while it is not found.</summary>
    public SimulatorSetupViewModel? Setup { get; }

    /// <summary>Whether the settings are shown, so that a new location is looked up at once.</summary>
    internal bool IsShown { get; set; }

    /// <summary>Where it is, when Melange does not find it: the program or its folder; empty to find it.</summary>
    [ObservableProperty]
    public partial string Executable { get; set; } = string.Empty;

    partial void OnExecutableChanged(string value)
    {
        _settings?.Update(s => _save(s, string.IsNullOrWhiteSpace(value) ? null : value.Trim()));
        if (IsShown)
        {
            _ = RefreshAsync();
        }
    }

    /// <summary>What looking for it came to, in a sentence; null until it is known.</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    /// <summary>The program Run uses; null when there is none.</summary>
    [ObservableProperty]
    public partial string? Location { get; private set; }

    /// <summary>Whether it is missing, or not where <see cref="Executable"/> says.</summary>
    [ObservableProperty]
    public partial bool HasProblem { get; private set; }

    /// <summary>Looks for it again and shows where it is. Of searches that overlap, the last one started counts.</summary>
    internal async Task RefreshAsync()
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

        var isConfigured = !string.IsNullOrWhiteSpace(Executable);
        var isElsewhere = isConfigured && found is not null && found.Source != ConfiguredSource;
        var name = found?.Version is { } version ? $"{Name} {version}" : Name;
        Location = found?.Executable;
        if (Setup is not null)
        {
            Setup.IsMissing = found is null or { Problem: not null };
        }

        HasProblem = isElsewhere || found?.Problem is not null || (found is null && (isConfigured || !_isOptional));
        Status = found switch
        {
            null when isConfigured => $"{Name} is not at this location, and was not found elsewhere.",
            null => $"{Name} was not found. Enter where it is above.",
            { Problem: { } problem } => $"{name} does not work with ngspice: {problem.TrimEnd('.')}. It is at:",
            _ when isElsewhere => $"{Name} is not at this location. Using {name}, found at:",
            _ when isConfigured => $"Using {name} at:",
            _ => $"Found {name} at:",
        };
    }
}
