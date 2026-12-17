namespace Melange.Application.Commands;

/// <summary>
/// Fuzzy matching for the command palette: the query's characters must appear in order; matches
/// at word starts, runs of consecutive characters and a match at the very start score higher.
/// </summary>
public static class FuzzyMatch
{
    /// <summary>The score of <paramref name="text"/> for <paramref name="query"/>, or null when it does not match. An empty query matches everything with 0.</summary>
    public static int? Score(string query, string text)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(text);
        query = query.Trim();
        if (query.Length == 0)
        {
            return 0;
        }

        var score = 0;
        var t = 0;
        var previous = -2;
        foreach (var q in query)
        {
            if (q == ' ')
            {
                continue;
            }

            var found = -1;
            // Prefer the next word start over the next plain occurrence.
            for (var i = t; i < text.Length; i++)
            {
                if (char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(q))
                {
                    if (found < 0)
                    {
                        found = i;
                    }

                    if (i == previous + 1 || IsWordStart(text, i))
                    {
                        found = i;
                        break;
                    }
                }
            }

            if (found < 0)
            {
                return null;
            }

            score += 1;
            if (found == 0)
            {
                score += 8;
            }
            else if (IsWordStart(text, found))
            {
                score += 6;
            }

            if (found == previous + 1)
            {
                score += 4;
            }
            else if (previous >= 0)
            {
                score -= Math.Min(3, found - previous - 1);
            }

            previous = found;
            t = found + 1;
        }

        return score;
    }

    private static bool IsWordStart(string text, int i) =>
        i == 0 || !char.IsLetterOrDigit(text[i - 1]) || (char.IsUpper(text[i]) && char.IsLower(text[i - 1]));
}
