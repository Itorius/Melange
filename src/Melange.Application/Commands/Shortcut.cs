namespace Melange.Application.Commands;

/// <summary>
/// Key gestures as text: modifiers in the order Ctrl, Shift, Alt, Meta, then one key, joined with
/// "+" ("Ctrl+Shift+P", "Home", "F5"). Key names are the front end's (Avalonia's Key names). "Ctrl"
/// means the platform's primary modifier: the front end shows and matches it as Cmd on macOS, so
/// stored bindings work on every OS.
/// </summary>
public static class Shortcut
{
    private static readonly string[] ModifierOrder = ["Ctrl", "Shift", "Alt", "Meta"];

    private static readonly Dictionary<string, string> ModifierAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = "Ctrl", ["control"] = "Ctrl", ["cmd"] = "Ctrl", ["command"] = "Ctrl", ["mod"] = "Ctrl",
        ["shift"] = "Shift",
        ["alt"] = "Alt", ["option"] = "Alt",
        ["meta"] = "Meta", ["win"] = "Meta", ["super"] = "Meta",
    };

    /// <summary>The canonical form of <paramref name="text"/>, or null if it is not a gesture.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // "Ctrl++" is Ctrl and the plus key.
        if (text.TrimEnd().EndsWith("++", StringComparison.Ordinal))
        {
            parts = [.. parts.Where(p => p.Length > 0), "Plus"];
        }

        if (parts.Any(p => p.Length == 0))
        {
            return null;
        }

        var modifiers = new HashSet<string>(StringComparer.Ordinal);
        string? key = null;
        foreach (var part in parts)
        {
            if (ModifierAliases.TryGetValue(part, out var modifier))
            {
                if (!modifiers.Add(modifier))
                {
                    return null;
                }
            }
            else if (key is null)
            {
                key = part.Length == 1 ? part.ToUpperInvariant() : char.ToUpperInvariant(part[0]) + part[1..];
            }
            else
            {
                return null;
            }
        }

        return key is null ? null : string.Join("+", ModifierOrder.Where(modifiers.Contains).Append(key));
    }

    /// <summary>Whether the gesture has no modifier other than Shift, so it would type text in a text box.</summary>
    public static bool IsPlainKey(string shortcut) =>
        !shortcut.Contains("Ctrl+", StringComparison.Ordinal) && !shortcut.Contains("Alt+", StringComparison.Ordinal) &&
        !shortcut.Contains("Meta+", StringComparison.Ordinal);
}
