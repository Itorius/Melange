namespace Melange.Application.Settings;

/// <summary>Per-user folders the app writes outside projects.</summary>
public static class AppFolders
{
    /// <summary>
    /// Where caches, logs and autosaves go: <c>%LOCALAPPDATA%\Melange</c> on Windows,
    /// <c>~/Library/Application Support/Melange/State</c> on macOS, and <c>$XDG_STATE_HOME/melange</c>
    /// (default <c>~/.local/state/melange</c>) elsewhere. The environment variable
    /// <c>MELANGE_STATE</c> gives another folder, as the tests do to leave the user's alone. Not created here.
    /// </summary>
    public static string State()
    {
        if (Environment.GetEnvironmentVariable("MELANGE_STATE") is { Length: > 0 } given)
        {
            return given;
        }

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
}
