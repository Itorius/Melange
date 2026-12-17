using Avalonia.Styling;
using Melange.Application.Settings;

namespace Melange.App.Services;

/// <summary>
/// The app's settings for this run: loaded once at start, saved after every change. A failed save
/// is reported through <see cref="SaveFailed"/> and never stops the app.
/// </summary>
public sealed class SettingsService
{
    private readonly SettingsStore _store;

    public SettingsService(SettingsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        var result = store.Load();
        Current = result.Settings;
        LoadWarning = result.Warning;
    }

    public UserSettings Current { get; }

    /// <summary>Why the settings file was not used at start, for the user; null when it was.</summary>
    public string? LoadWarning { get; }

    /// <summary>Raised after a change has been applied and saved.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised with the reason when the settings could not be written.</summary>
    public event EventHandler<string>? SaveFailed;

    /// <summary>Applies <paramref name="change"/>, saves, and raises <see cref="Changed"/>.</summary>
    public void Update(Action<UserSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        change(Current);
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Save()
    {
        try
        {
            _store.Save(Current);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveFailed?.Invoke(this, $"Could not save settings to {_store.Path}: {e.Message}");
        }
    }

    public static ThemeVariant ToThemeVariant(ThemePreference theme) => theme switch
    {
        ThemePreference.Light => ThemeVariant.Light,
        ThemePreference.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };
}
