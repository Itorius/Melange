using Melange.App.Services;
using Melange.Application.Commands;

namespace Melange.App.Commands;

/// <summary>Keeps the user's shortcut overrides in the settings file.</summary>
public static class CommandSettings
{
    /// <summary>Loads the saved overrides into <paramref name="registry"/> and saves every later change.</summary>
    public static void Bind(CommandRegistry registry, SettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(settings);
        registry.LoadOverrides(settings.Current.KeyBindings);
        registry.Changed += (_, _) => settings.Update(s => s.KeyBindings = new Dictionary<string, string>(registry.Overrides, StringComparer.Ordinal));
    }
}
