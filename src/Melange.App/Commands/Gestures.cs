using Avalonia.Input;
using Melange.Application.Commands;

namespace Melange.App.Commands;

/// <summary>
/// Converts between stored shortcuts (<see cref="Shortcut"/>) and Avalonia key gestures. "Ctrl" in
/// a stored shortcut is the primary modifier: Cmd on macOS, Ctrl elsewhere.
/// </summary>
public static class Gestures
{
    public static bool IsMacOS { get; set; } = OperatingSystem.IsMacOS();

    public static KeyGesture? ToKeyGesture(string? shortcut)
    {
        if (Shortcut.Normalize(shortcut) is not { } normalized)
        {
            return null;
        }

        var parts = normalized.Split('+');
        var modifiers = KeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            modifiers |= part switch
            {
                "Ctrl" => IsMacOS ? KeyModifiers.Meta : KeyModifiers.Control,
                "Meta" => IsMacOS ? KeyModifiers.Control : KeyModifiers.Meta,
                "Shift" => KeyModifiers.Shift,
                "Alt" => KeyModifiers.Alt,
                _ => KeyModifiers.None,
            };
        }

        return Enum.TryParse<Key>(parts[^1], ignoreCase: true, out var key) && key != Key.None ? new KeyGesture(key, modifiers) : null;
    }

    /// <summary>The stored form of a key press; null for a modifier key on its own.</summary>
    public static string? FromKey(Key key, KeyModifiers modifiers)
    {
        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            return null;
        }

        var parts = new List<string>();
        if (modifiers.HasFlag(IsMacOS ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (modifiers.HasFlag(IsMacOS ? KeyModifiers.Control : KeyModifiers.Meta))
        {
            parts.Add("Meta");
        }

        parts.Add(key.ToString());
        return Shortcut.Normalize(string.Join("+", parts));
    }

    /// <summary>How a shortcut is shown to the user: "Ctrl+O", or "⌘O" style text on macOS.</summary>
    public static string Display(string? shortcut) => ToKeyGesture(shortcut)?.ToString("p", null) ?? "";
}
