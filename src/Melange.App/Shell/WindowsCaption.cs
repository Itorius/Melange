using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Melange.App.Shell;

/// <summary>
/// Keeps Windows from drawing the window's caption text and icon. With the client area extended into the title bar,
/// Windows still draws the title and icon of the native caption at the top left, over the app's own icon and menu;
/// the top bar draws both itself. The caption buttons stay.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsCaption
{
    private const int NonClient = 1; // WTA_NONCLIENT
    private const uint NoDrawCaption = 0x1; // WTNCA_NODRAWCAPTION
    private const uint NoDrawIcon = 0x2; // WTNCA_NODRAWICON
    private const uint NoSysMenu = 0x4; // WTNCA_NOSYSMENU

    /// <summary>Hides the native caption's title and icon (and the menu the icon opens) on <paramref name="window"/>.</summary>
    /// <returns>Whether Windows took the change.</returns>
    public static bool HideTitleAndIcon(nint window)
    {
        var options = new ThemeOptions(NoDrawCaption | NoDrawIcon | NoSysMenu, NoDrawCaption | NoDrawIcon | NoSysMenu);
        return window != 0 && SetWindowThemeAttribute(window, NonClient, ref options, (uint)Marshal.SizeOf<ThemeOptions>()) == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ThemeOptions(uint Flags, uint Mask);

    [LibraryImport("uxtheme.dll")]
    private static partial int SetWindowThemeAttribute(nint window, int attribute, ref ThemeOptions options, uint size);
}
