using System.Text;

namespace Melange.Netlist;

/// <summary>Turns user names into identifiers every supported simulator accepts.</summary>
public static class SpiceNames
{
    /// <summary>
    /// Keeps ASCII letters, digits and <c>_</c>; anything else becomes <c>_</c>. The result is
    /// never empty. Case is kept (simulators ignore it).
    /// </summary>
    public static string Sanitize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            builder.Append(char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_');
        }

        return builder.Length == 0 ? "_" : builder.ToString();
    }

    /// <summary>Whether <see cref="Sanitize"/> leaves the name as it is, so that every supported simulator takes it.</summary>
    public static bool IsPlain(string name) => string.Equals(Sanitize(name), name, StringComparison.Ordinal);

    /// <summary>Returns <paramref name="name"/>, or it with <c>_2</c>, <c>_3</c>... added, so it is not in <paramref name="used"/>; then adds it.</summary>
    public static string MakeUnique(string name, ISet<string> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        var candidate = name;
        for (var n = 2; !used.Add(candidate); n++)
        {
            candidate = $"{name}_{n}";
        }

        return candidate;
    }
}
