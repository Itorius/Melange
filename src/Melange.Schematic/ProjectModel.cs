using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Melange.Core;

namespace Melange.Schematic;

/// <summary>
/// A <c>.model</c> or <c>.subckt</c> in the project's own library, which every sheet can use. A model and a subcircuit may
/// share a name, because parts tell them apart.
/// </summary>
/// <param name="Name">The name in the text.</param>
/// <param name="Text">The SPICE text, with the comments before it.</param>
/// <param name="IsSubcircuit">Whether it is a <c>.subckt</c>.</param>
public sealed partial record ProjectModel(string Name, string Text, bool IsSubcircuit = false)
{
    /// <summary>What a problem with this model refers to. Another name is another model.</summary>
    public ObjectId Id => ObjectId.FromName($"{(IsSubcircuit ? "subcircuit" : "model")}:{Name.ToUpperInvariant()}");

    /// <summary>The type of a <c>.model</c>, such as <c>NPN</c>; empty for a subcircuit, and for a variant (<c>ako:</c>) that names none.</summary>
    public string Type => IsSubcircuit ? "" : Header().Match(Text).Groups["type"].Value.ToUpperInvariant();

    public bool IsSame(ProjectModel other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return IsSubcircuit == other.IsSubcircuit && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Takes the models out of SPICE text. Comments stay with the model they precede. <paramref name="rest"/> is what
    /// is no model, as written.
    /// </summary>
    public static ImmutableList<ProjectModel> Read(string text, out string rest)
    {
        ArgumentNullException.ThrowIfNull(text);
        var models = ImmutableList.CreateBuilder<ProjectModel>();
        var others = new List<string>();
        var comments = new List<string>();
        var lines = Statements(text);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.TrimStart() is "" or ['*' or ';', ..])
            {
                comments.Add(line);
                continue;
            }

            if (Header().Match(line) is not { Success: true } header)
            {
                others.AddRange(comments);
                others.Add(line);
                comments.Clear();
                continue;
            }

            var isSubcircuit = header.Groups["card"].Value.Equals("subckt", StringComparison.OrdinalIgnoreCase);
            var end = isSubcircuit ? EndOf(lines, i) : i;
            if (end < 0)
            {
                others.AddRange(comments);
                others.AddRange(lines.Skip(i));
                comments.Clear();
                break;
            }

            models.Add(new ProjectModel(header.Groups["name"].Value, Trim(comments.Concat(lines.Skip(i).Take(end - i + 1))), isSubcircuit));
            comments.Clear();
            i = end;
        }

        others.AddRange(comments);
        rest = Trim(others);
        return models.ToImmutable();
    }

    /// <summary>The models as the text of a library file, which <see cref="Read"/> takes apart again.</summary>
    public static string Write(IEnumerable<ProjectModel> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        return string.Join("\n\n", models.Select(m => m.Text)) + "\n";
    }

    private static string Trim(IEnumerable<string> lines) => string.Join('\n', lines).Trim('\n', ' ', '\t');

    /// <summary>Lines with their <c>+</c> continuation lines attached.</summary>
    private static List<string> Statements(string text)
    {
        var lines = new List<string>();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd()))
        {
            if (lines.Count > 0 && line.TrimStart().StartsWith('+'))
            {
                lines[^1] += "\n" + line.TrimStart();
            }
            else
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    /// <summary>The line of the <c>.ends</c> that belongs to the <c>.subckt</c> at <paramref name="start"/>; -1 when there is none.</summary>
    private static int EndOf(List<string> lines, int start)
    {
        var depth = 0;
        for (var i = start; i < lines.Count; i++)
        {
            var card = lines[i].TrimStart().Split([' ', '\t', '\n'], 2)[0];
            depth += card.Equals(".subckt", StringComparison.OrdinalIgnoreCase) ? 1 : card.Equals(".ends", StringComparison.OrdinalIgnoreCase) ? -1 : 0;
            if (depth == 0)
            {
                return i;
            }
        }

        return -1;
    }

    [GeneratedRegex(@"^[ \t]*\.(?<card>model|subckt)[ \t]+(?<name>[^\s(]+)(?:[\s+]+(?:ako:\S+[\s+]+)?(?<type>[A-Za-z]\w*)(?=[\s(]|\z))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Header();
}
