namespace Melange.Application.Settings;

/// <summary>Per-user folders the app writes outside projects.</summary>
public static class AppFolders
{
    /// <summary>
    /// Where caches, logs and autosaves go: <c>%LOCALAPPDATA%\Melange</c> on Windows,
    /// <c>~/Library/Application Support/Melange/State</c> on macOS, and <c>$XDG_STATE_HOME/melange</c>
    /// (default <c>~/.local/state/melange</c>) elsewhere. Not created here.
    /// </summary>
    public static string State()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Melange");
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Melange", "State");
        }

        var state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        if (string.IsNullOrEmpty(state))
        {
            state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        }

        return Path.Combine(state, "melange");
    }

    /// <summary>
    /// Where imported model files are kept: <c>%LOCALAPPDATA%\Melange\models</c> on Windows,
    /// <c>~/Library/Application Support/Melange/Models</c> on macOS, and <c>$XDG_DATA_HOME/melange/models</c>
    /// (default <c>~/.local/share/melange/models</c>) elsewhere. Not created here.
    /// </summary>
    public static string Models()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(State(), "models");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(home, "Library", "Application Support", "Melange", "Models");
        }

        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(string.IsNullOrEmpty(data) ? Path.Combine(home, ".local", "share") : data, "melange", "models");
    }
}
