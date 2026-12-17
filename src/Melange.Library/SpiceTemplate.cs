using System.Collections.Immutable;
using System.Text;

namespace Melange.Library;

/// <summary>
/// A netlist line template. <c>{x}</c> is replaced by the value of <c>x</c>; <c>{?x:text}</c>
/// produces <c>text</c> (which may hold placeholders) only when <c>x</c> has a value;
/// <c>\{</c>, <c>\}</c> and <c>\\</c> are a literal brace or backslash. Values are inserted as they are, so a value
/// that is itself a brace expression (<c>{R*2}</c>) is not interpreted.
/// </summary>
public sealed class SpiceTemplate
{
    private readonly ImmutableArray<Segment> _segments;

    private SpiceTemplate(string text, ImmutableArray<Segment> segments)
    {
        Text = text;
        _segments = segments;
    }

    public string Text { get; }

    /// <summary>Every name the template refers to.</summary>
    public IReadOnlySet<string> Names => Collect(_segments).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static SpiceTemplate Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var position = 0;
        var segments = ParseSegments(text, ref position, nested: false);
        return new SpiceTemplate(text, segments);
    }

    /// <summary>Fills in the template; <paramref name="lookup"/> returns null for a name without a value.</summary>
    public string Render(Func<string, string?> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        var builder = new StringBuilder();
        Render(_segments, lookup, builder);
        return builder.ToString();
    }

    public override string ToString() => Text;

    private static void Render(ImmutableArray<Segment> segments, Func<string, string?> lookup, StringBuilder builder)
    {
        foreach (var segment in segments)
        {
            switch (segment)
            {
                case Literal literal:
                    builder.Append(literal.Text);
                    break;
                case Placeholder placeholder:
                    builder.Append(lookup(placeholder.Name));
                    break;
                case Conditional conditional when !string.IsNullOrEmpty(lookup(conditional.Name)):
                    Render(conditional.Body, lookup, builder);
                    break;
            }
        }
    }

    private static IEnumerable<string> Collect(ImmutableArray<Segment> segments) =>
        segments.SelectMany(s => s switch
        {
            Placeholder p => [p.Name],
            Conditional c => Collect(c.Body).Prepend(c.Name),
            _ => Enumerable.Empty<string>(),
        });

    private static ImmutableArray<Segment> ParseSegments(string text, ref int i, bool nested)
    {
        var segments = ImmutableArray.CreateBuilder<Segment>();
        var literal = new StringBuilder();

        void Flush()
        {
            if (literal.Length > 0)
            {
                segments.Add(new Literal(literal.ToString()));
                literal.Clear();
            }
        }

        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && text[i + 1] is '{' or '}' or '\\')
            {
                literal.Append(text[i + 1]);
                i += 2;
            }
            else if (c == '}')
            {
                if (!nested)
                {
                    throw new FormatException($"Unexpected '}}' at position {i} in template '{text}'.");
                }

                Flush();
                i++;
                return segments.ToImmutable();
            }
            else if (c == '{')
            {
                Flush();
                i++;
                var conditional = i < text.Length && text[i] == '?';
                if (conditional)
                {
                    i++;
                }

                var nameStart = i;
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                var name = text[nameStart..i];
                if (name.Length == 0)
                {
                    throw new FormatException($"Expected a name at position {nameStart} in template '{text}'.");
                }

                if (conditional)
                {
                    if (i >= text.Length || text[i] != ':')
                    {
                        throw new FormatException($"Expected ':' after '{{?{name}' in template '{text}'.");
                    }

                    i++;
                    segments.Add(new Conditional(name, ParseSegments(text, ref i, nested: true)));
                }
                else
                {
                    if (i >= text.Length || text[i] != '}')
                    {
                        throw new FormatException($"Expected '}}' after '{{{name}' in template '{text}'.");
                    }

                    i++;
                    segments.Add(new Placeholder(name));
                }
            }
            else
            {
                literal.Append(c);
                i++;
            }
        }

        if (nested)
        {
            throw new FormatException($"Unclosed '{{?' in template '{text}'.");
        }

        Flush();
        return segments.ToImmutable();
    }

    private abstract record Segment;

    private sealed record Literal(string Text) : Segment;

    private sealed record Placeholder(string Name) : Segment;

    private sealed record Conditional(string Name, ImmutableArray<Segment> Body) : Segment;
}
