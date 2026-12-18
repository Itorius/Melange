namespace Melange.App.Shell;

/// <summary>
/// How the window's top bar works on a platform. On Windows and macOS the window draws its own
/// title bar (the client area extends into it) and leaves room for the system's caption buttons:
/// on the right on Windows, the traffic lights on the left on macOS. macOS keeps its menu in the
/// system menu bar. On Linux the window keeps the native title bar, since not every window
/// manager lets an app draw one, and the top bar sits under it.
/// </summary>
/// <param name="IsDrawn">Whether the window draws its own title bar.</param>
/// <param name="HasNativeMenu">Whether the menu lives in the system menu bar instead of the window.</param>
/// <param name="LeftInset">Room left free for caption buttons on the left, in pixels.</param>
/// <param name="RightInset">Room left free for caption buttons on the right, in pixels.</param>
/// <param name="Height">The top bar's height, in pixels.</param>
public sealed record TitleBarLayout(bool IsDrawn, bool HasNativeMenu, double LeftInset, double RightInset, double Height)
{
    public static TitleBarLayout Windows { get; } = new(IsDrawn: true, HasNativeMenu: false, LeftInset: 0, RightInset: 140, Height: 40);

    public static TitleBarLayout MacOS { get; } = new(IsDrawn: true, HasNativeMenu: true, LeftInset: 78, RightInset: 0, Height: 40);

    public static TitleBarLayout Linux { get; } = new(IsDrawn: false, HasNativeMenu: false, LeftInset: 0, RightInset: 0, Height: 36);

    /// <summary>The layout for the platform this process runs on.</summary>
    public static TitleBarLayout Current =>
        OperatingSystem.IsWindows() ? Windows : OperatingSystem.IsMacOS() ? MacOS : Linux;
}
