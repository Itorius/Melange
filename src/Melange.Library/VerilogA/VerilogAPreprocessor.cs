using System.Text;

namespace Melange.Library.VerilogA;

internal enum VerilogAToken
{
    Word,
    Number,
    Text,
    Symbol,
}

internal readonly record struct Token(VerilogAToken Kind, string Value)
{
    public bool Is(string symbol) => Kind != VerilogAToken.Text && Value == symbol;
}

/// <summary>
/// The tokens of a Verilog-A source with its <c>`include</c>, <c>`define</c> and <c>`ifdef</c> worked out, as OpenVAF does before it compiles. It only
/// reads: what it does not understand is left to the compiler to report.
/// </summary>
internal sealed class VerilogAPreprocessor
{
    // A small file can ask for endless text with macros that use each other.
    private const int MaxTokens = 20_000_000;
    private const int MaxDepth = 64;

    // OpenVAF has these built in. Their constants are only needed for defaults, which are then shown as written.
    private static readonly HashSet<string> Standard = new(StringComparer.Ordinal)
    {
        "constants.vams", "constants.va", "constants.h", "disciplines.vams", "disciplines.va", "disciplines.h", "discipline.h",
    };

    private sealed record Macro(IReadOnlyList<string> Parameters, IReadOnlyList<Token> Body);

    private readonly Dictionary<string, Macro> _macros = new(StringComparer.Ordinal)
    {
        ["__OPENVAF__"] = new([], []),
        ["__VAMS__"] = new([], []),
        ["__VAMS_COMPACT_MODELING__"] = new([], []),
    };

    private readonly Func<string, string, (string File, string Text)?> _include;
    private readonly List<Token> _output = [];
    private int _steps;

    /// <param name="include">Gives the file that a file includes, by the name of the file it is in and the one it asks for; null when there is none.</param>
    private VerilogAPreprocessor(Func<string, string, (string File, string Text)?> include) => _include = include;

    /// <summary>The tokens of a source. Throws <see cref="InvalidDataException"/> when they would not end.</summary>
    public static List<Token> Run(string file, string text, Func<string, string, (string File, string Text)?> include)
    {
        var run = new VerilogAPreprocessor(include);
        run.File(file, text, 0);
        return run._output;
    }

    private void File(string file, string text, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidDataException("its files include each other without end");
        }

        // For each open `ifdef: whether its text counts now, whether one of its branches did, and whether what it is in counts.
        var conditions = new Stack<(bool Now, bool Done, bool Outside)>();
        var reader = new Lexer(text);
        bool Counts() => conditions.Count == 0 || conditions.Peek().Now;
        while (reader.Next() is { } token)
        {
            Count();
            if (!token.Value.StartsWith('`') || token.Kind != VerilogAToken.Word)
            {
                if (Counts())
                {
                    _output.Add(token);
                }

                continue;
            }

            switch (token.Value)
            {
                case "`ifdef" or "`ifndef":
                {
                    var outside = Counts();
                    var now = outside && _macros.ContainsKey(reader.NextOnLine()?.Value ?? "") == (token.Value == "`ifdef");
                    conditions.Push((now, now, outside));
                    break;
                }

                case "`elsif" when conditions.TryPop(out var last):
                {
                    var now = last is { Outside: true, Done: false } && _macros.ContainsKey(reader.NextOnLine()?.Value ?? "");
                    conditions.Push((now, last.Done || now, last.Outside));
                    break;
                }

                case "`else" when conditions.TryPop(out var last):
                    conditions.Push((last is { Outside: true, Done: false }, true, last.Outside));
                    break;
                case "`endif":
                    conditions.TryPop(out _);
                    break;
                case "`define":
                {
                    // Also where it does not count: its lines are not text.
                    var line = reader.RestOfDefinition();
                    if (Counts())
                    {
                        Define(line);
                    }

                    break;
                }

                case "`undef":
                {
                    var name = reader.NextOnLine()?.Value;
                    if (Counts() && name is not null)
                    {
                        _macros.Remove(name);
                    }

                    break;
                }

                case "`include":
                {
                    var name = reader.NextOnLine();
                    if (Counts() && name is { Kind: VerilogAToken.Text } wanted && _include(file, wanted.Value) is { } found)
                    {
                        File(found.File, found.Text, depth + 1);
                    }

                    break;
                }

                case "`resetall":
                    break;
                case "`default_discipline" or "`default_nodetype" or "`default_transition" or "`timescale" or "`begin_keywords" or "`end_keywords":
                    while (reader.NextOnLine() is not null)
                    {
                    }

                    break;
                default:
                    if (Counts())
                    {
                        Use(token.Value[1..], reader.Next, reader.PeekIsParenthesis, _output, 0);
                    }

                    break;
            }
        }
    }

    public static bool IsStandard(string file) => Standard.Contains(file);

    private void Count()
    {
        if (++_steps > MaxTokens)
        {
            throw new InvalidDataException("its macros make more text than a model has");
        }
    }

    private void Define(string line)
    {
        var reader = new Lexer(line);
        if (reader.Next() is not { Kind: VerilogAToken.Word } name)
        {
            return;
        }

        // Only a parenthesis right after the name starts parameters; another one is part of the text.
        var parameters = new List<string>();
        if (reader.IsAt('('))
        {
            reader.Next();
            while (reader.Next() is { } token && !token.Is(")"))
            {
                if (token.Kind == VerilogAToken.Word)
                {
                    parameters.Add(token.Value);
                }
            }
        }

        var body = new List<Token>();
        while (reader.Next() is { } token)
        {
            body.Add(token);
        }

        _macros[name.Value] = new Macro(parameters, body);
    }

    /// <summary>Writes what a macro stands for.</summary>
    private void Use(string name, Func<Token?> next, Func<bool> isParenthesis, List<Token> output, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidDataException($"its macro {name} uses itself");
        }

        if (!_macros.TryGetValue(name, out var macro))
        {
            // Such as a constant of OpenVAF's own files.
            output.Add(new Token(VerilogAToken.Word, name));
            return;
        }

        var arguments = new List<List<Token>>();
        if (macro.Parameters.Count > 0 && isParenthesis())
        {
            next();
            var level = 0;
            arguments.Add([]);
            while (next() is { } token)
            {
                Count();
                if (level == 0 && token.Is(")"))
                {
                    break;
                }

                if (level == 0 && token.Is(","))
                {
                    arguments.Add([]);
                    continue;
                }

                level += token.Is("(") || token.Is("[") || token.Is("{") ? 1 : token.Is(")") || token.Is("]") || token.Is("}") ? -1 : 0;
                arguments[^1].Add(token);
            }
        }

        var body = new List<Token>();
        foreach (var token in macro.Body)
        {
            Count();
            if (token.Kind == VerilogAToken.Word && macro.Parameters.IndexOf(token.Value) is >= 0 and var index && index < arguments.Count)
            {
                _steps += arguments[index].Count;
                body.AddRange(arguments[index]);
            }
            else
            {
                body.Add(token);
            }
        }

        var at = 0;
        while (at < body.Count)
        {
            Count();
            var token = body[at++];
            if (token.Kind == VerilogAToken.Word && token.Value.StartsWith('`'))
            {
                Use(token.Value[1..], () => at < body.Count ? body[at++] : null, () => at < body.Count && body[at].Is("("), output, depth + 1);
            }
            else
            {
                output.Add(token);
            }
        }
    }

    /// <summary>Takes a text apart, without its comments.</summary>
    private sealed class Lexer(string text)
    {
        private int _at;

        public Token? Next() => SkipSpace(staysOnLine: false) ? Read() : null;

        /// <summary>The next token of the same line; null at its end.</summary>
        public Token? NextOnLine() => SkipSpace(staysOnLine: true) ? Read() : null;

        /// <summary>Whether a character comes next, without space before it.</summary>
        public bool IsAt(char c) => _at < text.Length && text[_at] == c;

        public bool PeekIsParenthesis()
        {
            var at = _at;
            var isParenthesis = SkipSpace(staysOnLine: false) && text[_at] == '(';
            _at = at;
            return isParenthesis;
        }

        /// <summary>The rest of the line, and the next ones while they end in a backslash, without comments.</summary>
        public string RestOfDefinition()
        {
            var line = new StringBuilder();
            while (_at < text.Length)
            {
                if (text[_at] == '\\' && EndOfLineAt(_at + 1) is { } continued)
                {
                    line.Append(' ');
                    _at = continued;
                }
                else if (text[_at] == '\n')
                {
                    break;
                }
                else if (StartsWith("//"))
                {
                    // A backslash at the end of a comment continues the definition too.
                    while (_at < text.Length && text[_at] != '\n' && !(text[_at] == '\\' && EndOfLineAt(_at + 1) is not null))
                    {
                        _at++;
                    }
                }
                else if (StartsWith("/*"))
                {
                    SkipComment();
                    line.Append(' ');
                }
                else if (text[_at] == '"')
                {
                    var start = _at;
                    Read();
                    line.Append(text, start, _at - start);
                }
                else
                {
                    line.Append(text[_at++]);
                }
            }

            return line.ToString();
        }

        /// <summary>Where the next line starts when only space is left on this one.</summary>
        private int? EndOfLineAt(int at)
        {
            while (at < text.Length && text[at] is ' ' or '\t' or '\r')
            {
                at++;
            }

            return at >= text.Length ? at : text[at] == '\n' ? at + 1 : null;
        }

        private bool StartsWith(string what) => string.CompareOrdinal(text, _at, what, 0, what.Length) == 0;

        private void SkipComment()
        {
            var end = text.IndexOf("*/", _at + 2, StringComparison.Ordinal);
            _at = end < 0 ? text.Length : end + 2;
        }

        private bool SkipSpace(bool staysOnLine)
        {
            while (_at < text.Length)
            {
                if (text[_at] == '\n' && staysOnLine)
                {
                    return false;
                }

                if (char.IsWhiteSpace(text[_at]) || text[_at] is '\uFEFF')
                {
                    _at++;
                }
                else if (StartsWith("//"))
                {
                    var end = text.IndexOf('\n', _at);
                    _at = end < 0 ? text.Length : end;
                }
                else if (StartsWith("/*"))
                {
                    SkipComment();
                }
                else
                {
                    return true;
                }
            }

            return false;
        }

        private Token Read()
        {
            var start = _at;
            var c = text[_at++];
            if (c == '"')
            {
                while (_at < text.Length && text[_at] is not ('"' or '\n'))
                {
                    _at += text[_at] == '\\' ? 2 : 1;
                }

                _at = Math.Min(_at, text.Length);
                var value = text[(start + 1).._at];
                if (_at < text.Length && text[_at] == '"')
                {
                    _at++;
                }

                return new Token(VerilogAToken.Text, value);
            }

            if (char.IsAsciiLetter(c) || c is '_' or '`' or '$')
            {
                while (_at < text.Length && (char.IsAsciiLetterOrDigit(text[_at]) || text[_at] is '_' or '$'))
                {
                    _at++;
                }

                return new Token(VerilogAToken.Word, text[start.._at]);
            }

            if (char.IsAsciiDigit(c) || (c == '.' && _at < text.Length && char.IsAsciiDigit(text[_at])))
            {
                while (_at < text.Length && (char.IsAsciiLetterOrDigit(text[_at]) || text[_at] is '.' or '_' || (text[_at] is '+' or '-' && text[_at - 1] is 'e' or 'E')))
                {
                    _at++;
                }

                return new Token(VerilogAToken.Number, text[start.._at]);
            }

            if (_at < text.Length && ((c == '(' && text[_at] == '*') || (c == '*' && text[_at] == ')')))
            {
                _at++;
            }

            return new Token(VerilogAToken.Symbol, text[start.._at]);
        }
    }
}

file static class ListExtensions
{
    public static int IndexOf(this IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
            {
                return i;
            }
        }

        return -1;
    }
}
