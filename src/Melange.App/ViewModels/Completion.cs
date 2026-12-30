using Melange.Core.Units;

namespace Melange.App.ViewModels;

/// <summary>What could be typed at a place in a text: each of <see cref="Items"/> replaces <see cref="Length"/> characters from <see cref="Start"/>.</summary>
public sealed record Completion(int Start, int Length, IReadOnlyList<string> Items)
{
    /// <summary>More than this is not a help; typing on narrows it down.</summary>
    private const int MaxItems = 50;

    public static Completion None { get; } = new(0, 0, []);

    /// <summary>The text with an item put in, and where the caret goes.</summary>
    public (string Text, int Caret) Apply(string text, string item)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(item);
        return (string.Concat(text.AsSpan(0, Start), item, text.AsSpan(Start + Length)), Start + item.Length);
    }

    /// <summary>
    /// Suggests names for the word at the caret. <c>V(o</c> finds <c>V(out)</c>, and so does <c>ou</c>: a signal is also
    /// found by what is in its parentheses. In <c>V(a,b</c> the second net is completed on its own.
    /// </summary>
    /// <param name="text">The whole text.</param>
    /// <param name="caret">Where the user types.</param>
    /// <param name="names">The names there are, the likeliest first.</param>
    /// <param name="functions">Functions the text can use, without parentheses.</param>
    /// <param name="all">Suggests everything when nothing was typed yet, because the user asked for the list.</param>
    public static Completion Of(string text, int caret, IReadOnlyList<string> names, IReadOnlyCollection<string> functions, bool all = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(functions);
        caret = Math.Clamp(caret, 0, text.Length);
        var (open, word) = SignalAt(text, caret);
        if (open >= 0)
        {
            // Inside V( or I(: up to the closing parenthesis is part of the name.
            var end = caret;
            while (end < text.Length && IsNameCharacter(text[end]))
            {
                end++;
            }

            if (end < text.Length && text[end] == ')')
            {
                end++;
            }

            var comma = text.IndexOf(',', open, caret - open);
            if (comma < 0)
            {
                return Make(word, end - word, Matches(names, text[word..caret]), text[word..end]);
            }

            var start = comma + 1;
            while (start < caret && text[start] == ' ')
            {
                start++;
            }

            var kind = text[word..(open + 1)];
            var nets = names.Where(n => n.StartsWith(kind, StringComparison.OrdinalIgnoreCase)).Select(n => n[kind.Length..]).ToList();
            return Make(start, end - start, Matches(nets, text[start..caret]), text[start..end]);
        }

        word = caret;
        while (word > 0 && IsNameCharacter(text[word - 1]))
        {
            word--;
        }

        var typed = text[word..caret];
        if (typed.Length == 0 ? !all : char.IsAsciiDigit(typed[0]) || typed[0] == '.')
        {
            return None;
        }

        var after = caret;
        while (after < text.Length && IsNameCharacter(text[after]))
        {
            after++;
        }

        var found = typed.Length == 0
            ? names
            : [.. Matches(names, typed), .. functions.Where(f => f.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Select(f => $"{f}(")];
        return after < text.Length && text[after] == '(' ? None : Make(word, after - word, found, text[word..after]);
    }

    /// <summary>
    /// Suggests parameters for the word at the caret of a value. A value uses them in braces, so outside braces the braces
    /// come with the name: <c>Rl</c> becomes <c>{Rload}</c>.
    /// </summary>
    /// <param name="text">The whole value.</param>
    /// <param name="caret">Where the user types.</param>
    /// <param name="names">The parameters there are, the likeliest first.</param>
    /// <param name="all">Suggests everything when nothing was typed yet, because the user asked for the list.</param>
    /// <param name="isExpression">Whether the value is an expression as it is, without braces.</param>
    public static Completion OfParameters(string text, int caret, IReadOnlyList<string> names, bool all = false, bool isExpression = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(names);
        caret = Math.Clamp(caret, 0, text.Length);
        var isInside = isExpression || text.LastIndexOf('{', Math.Max(caret - 1, 0), caret) > text.LastIndexOf('}', Math.Max(caret - 1, 0), caret);
        var (start, end) = (caret, caret);
        while (start > 0 && IsParameterCharacter(text[start - 1]))
        {
            start--;
        }

        while (end < text.Length && IsParameterCharacter(text[end]))
        {
            end++;
        }

        // 4k7 is a number, and so is what follows the point of 1.5k.
        var typed = text[start..caret];
        if ((typed.Length == 0 && !all) || (start < text.Length && start < end && char.IsAsciiDigit(text[start])) || (start > 0 && text[start - 1] == '.') || (end < text.Length && text[end] == '('))
        {
            return None;
        }

        var found = names.Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .Concat(names.Where(n => typed.Length > 0 && n.IndexOf(typed, StringComparison.OrdinalIgnoreCase) > 0));
        return isInside
            ? Make(start, end - start, found.Concat(ScalarExpression.FunctionNames.Where(f => typed.Length > 0 && f.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Select(f => $"{f}(")), text[start..end])
            : Make(start, end - start, found.Select(n => $"{{{n}}}"), "");
    }

    private static bool IsParameterCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    /// <summary>The names that start with what was typed, then those whose part in parentheses does, then those that have it anywhere.</summary>
    private static IEnumerable<string> Matches(IReadOnlyList<string> names, string typed)
    {
        // V(ut) should still find V(out), so what is in the parentheses is looked for on its own.
        var open = typed.IndexOf('(', StringComparison.Ordinal);
        var (kind, inner) = open < 0 ? ("", typed) : (typed[..(open + 1)], typed[(open + 1)..]);
        return names
            .Select(n => (Name: n, Rank: Rank(n)))
            .Where(n => n.Rank < 3)
            .OrderBy(n => n.Rank)
            .Select(n => n.Name);

        int Rank(string name)
        {
            if (name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            if (!name.StartsWith(kind, StringComparison.OrdinalIgnoreCase))
            {
                return 3;
            }

            var at = name.IndexOf(inner, name.IndexOf('(', StringComparison.Ordinal) + 1, StringComparison.OrdinalIgnoreCase);
            return at < 0 ? 3 : at == name.IndexOf('(', StringComparison.Ordinal) + 1 ? 1 : 2;
        }
    }

    /// <summary>Nothing to suggest when what is there is already one of the names.</summary>
    private static Completion Make(int start, int length, IEnumerable<string> items, string current)
    {
        var found = items.Take(MaxItems).ToList();
        return found.Count == 0 || found.Contains(current, StringComparer.OrdinalIgnoreCase) ? None : new Completion(start, length, found);
    }

    /// <summary>The parenthesis of the <c>V(</c> or <c>I(</c> the caret is in, and where its name starts; (-1, 0) outside one.</summary>
    private static (int Open, int Word) SignalAt(string text, int caret)
    {
        var depth = 0;
        for (var i = caret - 1; i >= 0; i--)
        {
            if (text[i] == ')')
            {
                depth++;
            }
            else if (text[i] == '(' && depth-- == 0)
            {
                var word = i;
                while (word > 0 && IsNameCharacter(text[word - 1]))
                {
                    word--;
                }

                var kind = text[word..i];
                return kind.Equals("V", StringComparison.OrdinalIgnoreCase) || (kind.StartsWith("I", StringComparison.OrdinalIgnoreCase) && kind.Length <= 2 && !kind.Equals("im", StringComparison.OrdinalIgnoreCase))
                    ? (i, word)
                    : (-1, 0);
            }
        }

        return (-1, 0);
    }

    private static bool IsNameCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '$' or '#';
}
