using System.Text.RegularExpressions;

namespace Melange.Formats.LTspice.Models;

/// <summary>
/// Finds what the nodes of a subcircuit are, which SPICE has no syntax for: manufacturers write it in the comments next to
/// the <c>.subckt</c> line, in a few customary ways.
/// </summary>
internal static partial class NodeLabels
{
    private const int LongestLabel = 40;

    /// <summary>A label for every node, in their order; null when the comments do not have them all.</summary>
    public static IReadOnlyList<string>? Find(IReadOnlyList<string> nodes, IReadOnlyList<string> before, IReadOnlyList<string> after) =>
        nodes.Count == 0 ? null
            : Ladder(nodes.Count, before)
            ?? Row(nodes.Count, before.Reverse().Take(6).Concat(after.Take(4)))
            ?? List(nodes, [.. before, .. after])
            ?? Pairs(nodes, [.. before, .. after]);

    /// <summary><c>* Pin Assign : 1=Drain 2=Gate 3=Source</c>, all in one line.</summary>
    private static List<string>? Pairs(IReadOnlyList<string> nodes, IReadOnlyList<string> comments)
    {
        foreach (var comment in comments)
        {
            var pairs = Pair().Matches(comment);
            if (pairs.Count == nodes.Count && pairs.Select(p => p.Groups[1].Value).SequenceEqual(nodes, StringComparer.OrdinalIgnoreCase))
            {
                return [.. pairs.Select(p => p.Groups[2].Value)];
            }
        }

        return null;
    }

    /// <summary>
    /// <code>
    /// * connections: non-inverting input
    /// *              | inverting input
    /// *              | | output
    /// *              | | |
    /// </code>
    /// </summary>
    private static List<string>? Ladder(int count, IReadOnlyList<string> comments)
    {
        // The rung after the last label has only bars; go up from there to the label without one.
        for (var last = comments.Count - 1; last >= 0; last--)
        {
            var (bars, text) = Rung(comments[last]);
            if (bars != count - 1 || text.Length == 0)
            {
                continue;
            }

            var labels = new List<string> { text };
            for (var i = last - 1; i >= 0 && labels.Count < count; i--)
            {
                var wanted = count - 1 - labels.Count;
                var (rungBars, rungText) = Rung(comments[i]);
                if (rungBars == wanted && rungText.Length > 0)
                {
                    labels.Add(wanted == 0 ? FirstLabel(rungText) : rungText);
                }
                else if (rungBars != wanted + 1 || rungText.Length > 0)
                {
                    break;
                }
            }

            if (labels.Count == count && count > 1 && labels.TrueForAll(l => l.Length is > 0 and <= LongestLabel))
            {
                labels.Reverse();
                return labels;
            }
        }

        return null;
    }

    /// <summary>How many bars a line of the ladder starts with, and the text after them.</summary>
    private static (int Bars, string Text) Rung(string comment)
    {
        var text = comment.Trim().Trim('*').AsSpan();
        var bars = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '|' or '¦')
            {
                bars++;
            }
            else if (!char.IsWhiteSpace(text[i]))
            {
                return (bars, text[i..].Trim().ToString());
            }
        }

        return (bars, "");
    }

    /// <summary>The first label shares its line with a heading ("connections:", "Node assignments"), set apart by a colon or a gap.</summary>
    private static string FirstLabel(string text)
    {
        var colon = text.LastIndexOf(':');
        var label = colon >= 0 && colon < text.Length - 1 ? text[(colon + 1)..].Trim() : text;
        return Gap().Split(label)[^1].Trim();
    }

    /// <summary><c>* Connections: D G S</c>, or the names in a row over or under the nodes.</summary>
    private static List<string>? Row(int count, IEnumerable<string> comments)
    {
        foreach (var comment in comments)
        {
            var text = Heading().Replace(comment.Trim().Trim('*').Trim(), "");
            var words = text.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == count && count > 1 && words.All(w => ShortName().IsMatch(w)) && words.Distinct(StringComparer.OrdinalIgnoreCase).Count() == count
                && words.Count(w => KnownName().IsMatch(w)) * 2 > count)
            {
                return [.. words];
            }
        }

        return null;
    }

    /// <summary>A line for every node: <c>* 1 = Drain</c>, <c>* Pin 1: Drain</c> or <c>* VOUT 5</c>.</summary>
    private static List<string>? List(IReadOnlyList<string> nodes, IReadOnlyList<string> comments)
    {
        if (nodes.Count < 2)
        {
            return null;
        }

        var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var comment in comments)
        {
            var text = comment.Trim().Trim('*', '&').Trim();
            if (NodeThenLabel().Match(text) is { Success: true } first)
            {
                after.TryAdd(first.Groups["node"].Value, first.Groups["label"].Value.Trim());
            }

            if (LabelThenNode().Match(text) is { Success: true } second)
            {
                before.TryAdd(second.Groups["node"].Value, second.Groups["label"].Value.Trim());
            }
        }

        foreach (var found in new[] { after, before })
        {
            var labels = nodes.Select(n => found.GetValueOrDefault(n)).OfType<string>().ToList();
            if (labels.Count == nodes.Count && labels.TrueForAll(l => l.Length <= LongestLabel) && labels.Distinct(StringComparer.OrdinalIgnoreCase).Count() == labels.Count)
            {
                return labels;
            }
        }

        return null;
    }

    [GeneratedRegex(@"(?<!\S)(\w+)\s*=\s*([A-Za-z][\w+\-]*)", RegexOptions.CultureInvariant)]
    private static partial Regex Pair();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Gap();

    [GeneratedRegex(@"^(external\s+)?(connections?|terminals?|pin\s*(out|s|order|names?|config(uration)?)?(\s+order)?|nodes?(\s+(assignments?|order))?|order)\s*[:=]?\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(?!\d+$)[A-Za-z0-9+\-_/#~]{1,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName();

    [GeneratedRegex(@"^(D|G|S|A|K|C|B|E|drain|gate|source|anode|cathode|collector|base|emitter|sense|kelvin|tj|tcase|tc|[+-]?in[+-pn]?|in\d?[+-]?|v?in|v?out[+-]?|en|shdn|fb|ref|gnd|com|adj|bp|v[+-]|vcc|vdd|vss|vee|vs[+-]?|[+-]v?|trig|dis|reset)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KnownName();

    [GeneratedRegex(@"^(?:(?:pin|node|terminal)\s*(?:no\.?|number)?\s*)?#?(?<node>\w+)\s*(?:[:=)]|-+>?|\s)\s*(?<label>[A-Za-z+\-][^=:;]*?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NodeThenLabel();

    [GeneratedRegex(@"^(?<label>[A-Za-z+\-][\w+\-/ ]*?)\s*(?:[:=]|-+>?|\s)\s*(?:(?:pin|node)\s*)?(?<node>\d+)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelThenNode();
}
