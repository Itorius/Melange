using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Melange.Core;

namespace Melange.Library.CodeBlocks;

/// <summary>A module in a file.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Line">Its line, from 1.</param>
/// <param name="Start">Where its name ends in the text.</param>
/// <param name="End">Where its <c>endmodule</c> is.</param>
internal sealed record VerilogModule(string Name, int Line, int Start, int End);

/// <summary>A parameter of a module or package.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Value">The expression for its default; empty without one.</param>
/// <param name="IsLocal">Whether only the source sets it.</param>
/// <param name="IsNumber">False for a text and a type.</param>
/// <param name="IsWhole">Whether its type has no fractions.</param>
/// <param name="IsReal">Whether its type has fractions.</param>
/// <param name="Line">Its line, from 1.</param>
/// <param name="Comment">The comment behind it.</param>
internal sealed record VerilogParameter(string Name, string Value, bool IsLocal, bool IsNumber, bool IsWhole, bool IsReal, int Line, string Comment);

/// <summary>A port of a module.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="IsOutput">Whether the module sets it.</param>
/// <param name="Ranges">What is in its brackets.</param>
/// <param name="TypeWidth">How many bits its type has without brackets, for an <c>integer</c> and such; null for a single bit.</param>
/// <param name="Line">Its line, from 1.</param>
/// <param name="Problem">Why it cannot be a pin.</param>
internal sealed record VerilogPort(string Name, bool IsOutput, ImmutableArray<(string First, string Last)> Ranges, int? TypeWidth, int Line, string? Problem = null);

/// <summary>
/// The modules of a Verilog file, with their ports and parameters as the source has them. It knows the preprocessor as far as headers of modules need it:
/// macros without arguments, conditions and included files.
/// </summary>
internal sealed partial class VerilogSource
{
    private const int MaxIncluded = 20;

    private readonly Dictionary<string, string> _macros = new(StringComparer.Ordinal);
    private readonly ImmutableArray<CodeFile> _files;
    private readonly string _blank;
    private readonly string _code;

    /// <param name="file">The file.</param>
    /// <param name="files">It, and the files it uses.</param>
    public VerilogSource(CodeFile file, ImmutableArray<CodeFile> files)
    {
        _files = files;
        Text = file.Text.ReplaceLineEndings("\n");
        _blank = Blank(Text);
        foreach (var used in files.Where(f => f != file && CodeBlock.IsVerilogName(f.Name)))
        {
            AddPackages(Preprocess(used.Text.ReplaceLineEndings("\n"), 0));
        }

        _macros.Clear();
        _code = Preprocess(Text, 0);
        AddPackages(_code);

        // The block is what the others of the file do not use. Of several it is the one with the name of the file, as a test bench can use it.
        ImmutableArray<VerilogModule> modules = [.. ModulePattern().Matches(_code).Select(m => new VerilogModule(m.Groups["name"].Value, LineAt(m.Index), m.Index + m.Length, EndOf(m.Index)))];
        Block = modules.FirstOrDefault(m => m.Name.Equals(Path.GetFileNameWithoutExtension(file.Name), StringComparison.OrdinalIgnoreCase))
            ?? modules.FirstOrDefault(m => !modules.Any(o => o != m && Word().Matches(_code[o.Start..o.End]).Any(w => w.Value == m.Name)))
            ?? modules.FirstOrDefault();

        int EndOf(int start) => _code.IndexOf("endmodule", start, StringComparison.Ordinal) is >= 0 and var end ? end : _code.Length;
    }

    public string Text { get; }

    /// <summary>The module that is the block; null when the file has none.</summary>
    public VerilogModule? Block { get; }

    /// <summary>The constants of packages, with and without the name of the package in front.</summary>
    public Dictionary<string, VerilogParameter> PackageConstants { get; } = new(StringComparer.Ordinal);

    /// <summary>The modules, interfaces and packages that a text defines.</summary>
    public static IEnumerable<string> NamesIn(string text) => Definition().Matches(Blank(text)).Select(m => m.Groups["name"].Value);

    /// <summary>The files that a text includes.</summary>
    public static IEnumerable<string> IncludesIn(string text) => Include().Matches(Comment().Replace(text, m => m.Value[0] == '"' ? m.Value : " ")).Select(m => m.Groups["file"].Value);

    /// <summary>All names in a text.</summary>
    public static IEnumerable<string> WordsIn(string text) => Word().Matches(Blank(text)).Select(m => m.Value).Distinct();

    /// <summary>The parameters of a module, in their order.</summary>
    public IReadOnlyList<VerilogParameter> ParametersOf(VerilogModule module)
    {
        var (head, _, body) = PartsOf(module);
        var found = new List<VerilogParameter>();
        if (head is var (from, to) && to > from)
        {
            Read(from, to, isLocal: false);
        }

        // With a list in the header, those in the body are not for others to set.
        ReadBody(_code, body, module.End, head is not null, found);
        return found;

        void Read(int start, int end, bool isLocal)
        {
            string? kind = null, type = null;
            foreach (var (text, at) in Split(_code, start, end))
            {
                Add(found, _code, text, at, isLocal, ref kind, ref type);
            }
        }
    }

    /// <summary>The ports of a module, in their order.</summary>
    public IReadOnlyList<VerilogPort> PortsOf(VerilogModule module)
    {
        var (_, list, body) = PartsOf(module);
        if (list is not var (start, end))
        {
            return [];
        }

        var items = Split(_code, start, end).Where(i => i.Text.Trim().Length > 0).ToList();
        if (items.Exists(i => Direction().IsMatch(i.Text)))
        {
            return Declared(items);
        }

        // Only names, whose directions are in the body.
        var inBody = BodyPort().Matches(WithoutFunctions(_code[body..module.End]))
            .SelectMany(m => Declared([.. Split(_code, body + m.Groups["port"].Index, body + m.Groups["port"].Index + m.Groups["port"].Length)]))
            .DistinctBy(p => p.Name).ToDictionary(p => p.Name, StringComparer.Ordinal);
        return [.. items.Select(i => inBody.GetValueOrDefault(i.Text.Trim()) ?? new VerilogPort(i.Text.Trim(), false, [], null, LineOf(i), $"\"{i.Text.Trim()}\" has no direction. Declare it as an input or output."))];
    }

    private List<VerilogPort> Declared(IReadOnlyList<(string Text, int At)> items)
    {
        var ports = new List<VerilogPort>();
        var (direction, types, range) = ("", "", "");
        foreach (var item in items)
        {
            var line = LineOf(item);
            if (Port().Match(item.Text) is not { Success: true } port)
            {
                ports.Add(new("", false, [], null, line, $"\"{Shown(item.Text)}\" can't be read as a pin. Write it as input name or output [7:0] name."));
                continue;
            }

            // What is left out is as before: input [3:0] a, b.
            var (ownTypes, ownRange) = (port.Groups["types"].Value.Trim(), port.Groups["range"].Value.Trim());
            if (port.Groups["direction"].Success)
            {
                (direction, types, range) = (port.Groups["direction"].Value, ownTypes, ownRange);
            }
            else if (ownTypes.Length + ownRange.Length > 0)
            {
                (types, range) = (ownTypes, ownRange);
            }

            var name = port.Groups["name"].Value;
            var words = types.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var typeWidth = words.Select(w => w switch { "integer" or "int" => 32, "byte" => 8, "shortint" => 16, "longint" or "time" => 64, _ => (int?)null }).FirstOrDefault(w => w is not null);
            var ranges = Ranges(range);
            var problem = direction is "inout" or "ref" ? $"{name} is an {direction}. A block has only inputs and outputs, so make two of it."
                : port.Groups["array"].Success ? $"{name} is an array. Make one pin of its bits."
                : words.Contains("real") || words.Contains("shortreal") || words.Contains("realtime") ? $"{name} is a real number. A pin has bits."
                : ranges is null ? $"The width of {name}, {range}, can't be read. Write it as [7:0]."
                : null;
            ports.Add(new(name, direction == "output", ranges ?? [], typeWidth, line, problem));
        }

        return ports;
    }

    private static ImmutableArray<(string, string)>? Ranges(string text)
    {
        var ranges = ImmutableArray.CreateBuilder<(string, string)>();
        for (var at = 0; at < text.Length; at++)
        {
            if (text[at] != '[')
            {
                continue;
            }

            var end = Closing(text, at);
            var (depth, choices, colon) = (0, 0, -1);
            for (var i = at + 1; i < end && colon < 0; i++)
            {
                depth += text[i] switch { '(' or '[' or '{' => 1, ')' or ']' or '}' => -1, _ => 0 };
                if (depth == 0 && text[i] == '?')
                {
                    choices++;
                }
                else if (depth == 0 && text[i] == ':' && text[i + 1] == ':')
                {
                    i++; // The name of a package is before it.
                }
                else if (depth == 0 && text[i] == ':' && --choices < 0)
                {
                    colon = i;
                }
            }

            if (colon < 0)
            {
                return null;
            }

            ranges.Add((text[(at + 1)..colon].Trim(), text[(colon + 1)..end].Trim()));
            at = end;
        }

        return ranges.ToImmutable();
    }

    private void AddPackages(string code)
    {
        foreach (Match package in Package().Matches(code))
        {
            var found = new List<VerilogParameter>();
            ReadBody(code, package.Groups["body"].Index, package.Groups["body"].Index + package.Groups["body"].Length, true, found);
            foreach (var constant in found)
            {
                PackageConstants[constant.Name] = constant;
                PackageConstants[$"{package.Groups["name"].Value}::{constant.Name}"] = constant;
            }
        }
    }

    private void ReadBody(string code, int start, int end, bool isLocal, List<VerilogParameter> found)
    {
        foreach (Match declaration in BodyParameter().Matches(WithoutFunctions(code[start..end])))
        {
            string? kind = null, type = null;
            var group = declaration.Groups["parameter"];
            foreach (var (text, at) in Split(code, start + group.Index, start + group.Index + group.Length))
            {
                Add(found, code, text, at, isLocal, ref kind, ref type);
            }
        }
    }

    private void Add(List<VerilogParameter> found, string code, string text, int at, bool isLocal, ref string? kind, ref string? type)
    {
        if (Parameter().Match(text) is not { Success: true } match)
        {
            return;
        }

        if (match.Groups["kind"].Success)
        {
            (kind, type) = (match.Groups["kind"].Value, null);
        }

        if (match.Groups["type"].Length + match.Groups["range"].Length > 0)
        {
            type = match.Groups["type"].Value + match.Groups["range"].Value;
        }

        var words = Word().Matches(type ?? "").Select(w => w.Value).ToList();
        var isReal = words.Contains("real") || words.Contains("realtime") || words.Contains("shortreal");

        // A text was blanked, and is an empty value now.
        var isNumber = !words.Contains("string") && !words.Contains("type") && (match.Groups["value"].Success ? match.Groups["value"].Value.Trim().Length > 0 : !match.Groups["equals"].Success);
        var line = LineOf((text, at), code);
        found.Add(new(match.Groups["name"].Value, match.Groups["value"].Value.Trim(), isLocal || kind == "localparam", isNumber, !isReal && type is { Length: > 0 }, isReal, line, ReferenceEquals(code, _code) ? CommentOn(line) : ""));
    }

    /// <summary>Where the parameters and the ports of a module are, without their parentheses, and where its body starts.</summary>
    private ((int Start, int End)? Parameters, (int Start, int End)? Ports, int Body) PartsOf(VerilogModule module)
    {
        (int, int)? parameters = null, ports = null;
        for (var at = module.Start; at < module.End; at++)
        {
            switch (_code[at])
            {
                case ';' when !ImportBefore().IsMatch(_code[module.Start..at]) || ports is not null:
                    return (parameters, ports, at + 1);
                case '(':
                    var end = Math.Min(Closing(_code, at), module.End);
                    if (_code[module.Start..at].TrimEnd().EndsWith('#'))
                    {
                        parameters = (at + 1, end);
                    }
                    else
                    {
                        ports = (at + 1, end);
                    }

                    at = end;
                    break;
            }
        }

        return (parameters, ports, module.End);
    }

    private static int Closing(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            depth += text[i] switch { '(' or '[' or '{' => 1, ')' or ']' or '}' => -1, _ => 0 };
            if (depth == 0)
            {
                return i;
            }
        }

        return text.Length;
    }

    private static IEnumerable<(string Text, int At)> Split(string code, int start, int end)
    {
        var (depth, from) = (0, start);
        for (var i = start; i < end; i++)
        {
            depth += code[i] switch { '(' or '[' or '{' => 1, ')' or ']' or '}' => -1, _ => 0 };
            if (code[i] == ',' && depth == 0)
            {
                yield return (code[from..i], from);
                from = i + 1;
            }
        }

        yield return (code[from..end], from);
    }

    /// <summary>
    /// The text without comments and attributes, with macros in place and without what conditions leave out. Every line stays at its place. What it
    /// defines is in <see cref="_macros"/>.
    /// </summary>
    private string Preprocess(string text, int depth)
    {
        var (lines, blank) = (text.Split('\n'), Blank(text).Split('\n'));
        var conditions = new Stack<(bool IsActive, bool WasActive)>();
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < blank.Length; i++)
        {
            if (i > 0)
            {
                result.Append('\n');
            }

            var isActive = conditions.All(c => c.IsActive);
            if (Directive().Match(blank[i]) is not { Success: true } directive)
            {
                result.Append(isActive ? Expand(blank[i]) : "");
                continue;
            }

            var (name, rest) = (directive.Groups["rest"].Value.Trim().Split(' ', '\t')[0], directive.Groups["rest"].Value);
            switch (directive.Groups["name"].Value)
            {
                case "ifdef":
                    conditions.Push((_macros.ContainsKey(name), _macros.ContainsKey(name)));
                    break;
                case "ifndef":
                    conditions.Push((!_macros.ContainsKey(name), !_macros.ContainsKey(name)));
                    break;
                case "elsif" when conditions.TryPop(out var before):
                    conditions.Push((!before.WasActive && _macros.ContainsKey(name), before.WasActive || _macros.ContainsKey(name)));
                    break;
                case "else" when conditions.TryPop(out var before):
                    conditions.Push((!before.WasActive, true));
                    break;
                case "endif":
                    conditions.TryPop(out _);
                    break;
                case "define":
                    while (rest.TrimEnd().EndsWith('\\') && i + 1 < blank.Length)
                    {
                        rest = rest.TrimEnd()[..^1] + blank[++i];
                        result.Append('\n');
                    }

                    if (isActive && Define().Match(rest) is { Success: true } define)
                    {
                        _macros[define.Groups["name"].Value] = define.Groups["value"].Value.Trim();
                    }

                    break;
                case "undef" when isActive:
                    _macros.Remove(name);
                    break;
                case "include" when isActive && depth < MaxIncluded && Include().Match(lines[i]) is { Success: true } include:
                    // Only what it defines matters: a header of a module is not in pieces.
                    if (_files.FirstOrDefault(f => f.Name.EndsWith(include.Groups["file"].Value.Replace('\\', '/').Split('/')[^1], StringComparison.OrdinalIgnoreCase)) is { } included)
                    {
                        Preprocess(included.Text.ReplaceLineEndings("\n"), depth + 1);
                    }

                    break;
            }
        }

        return result.ToString();
    }

    private string Expand(string line)
    {
        for (var tries = 0; tries < MaxIncluded && line.Contains('`', StringComparison.Ordinal); tries++)
        {
            line = Macro().Replace(line, m => _macros.TryGetValue(m.Groups["name"].Value, out var value) ? value : m.Value);
        }

        return line;
    }

    /// <summary>The text with spaces for comments, attributes and what is in quotes, so that every character stays at its place.</summary>
    private static string Blank(string text) => Comment().Replace(text, m => string.Concat(m.Value.Select(c => c == '\n' ? '\n' : ' ')));

    /// <summary>The same for functions and tasks, which have inputs of their own.</summary>
    private static string WithoutFunctions(string code) => Function().Replace(code, m => new string([.. m.Value.Select(c => c == '\n' ? '\n' : ' ')]));

    private int LineAt(int index) => _code.AsSpan(0, index).Count('\n') + 1;

    private int LineOf((string Text, int At) item) => LineOf(item, _code);

    private static int LineOf((string Text, int At) item, string code) => code.AsSpan(0, item.At + item.Text.Length - item.Text.TrimStart().Length).Count('\n') + 1;

    private string CommentOn(int line)
    {
        var (written, blank) = (Text.Split('\n')[line - 1], _blank.Split('\n')[line - 1]);
        var at = blank.TrimEnd().Length;
        return at < written.Length && written[at..].Trim() is ['/', '/' or '*', ..] comment ? comment.TrimStart('/', '*', '<', '!').TrimEnd('/', '*').Trim() : "";
    }

    private static string Shown(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex(@"//[^\n]*|/\*(?s:.*?)\*/|\(\*(?!\s*\))(?s:.*?)\*\)|""(?:[^""\\\n]|\\.)*""", RegexOptions.CultureInvariant)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\A\s*`(?<name>ifdef|ifndef|elsif|else|endif|define|undef|include|timescale|default_nettype|resetall|celldefine|endcelldefine|line|pragma|begin_keywords|end_keywords|nounconnected_drive|unconnected_drive)\b(?<rest>.*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Directive();

    [GeneratedRegex(@"\A\s+(?<name>[A-Za-z_]\w*)(?:\s+(?<value>.*))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Define();

    [GeneratedRegex(@"`(?<name>[A-Za-z_]\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex Macro();

    [GeneratedRegex(@"^[ \t]*`include[ \t]*""(?<file>[^""\n]+)""", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Include();

    [GeneratedRegex(@"(?<![\w$'])[A-Za-z_][\w$]*", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex(@"\b(?:module|macromodule|interface|package)\s+(?:(?:automatic|static)\s+)?(?<name>[A-Za-z_]\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex Definition();

    [GeneratedRegex(@"\b(?:module|macromodule)\s+(?:(?:automatic|static)\s+)?(?<name>[A-Za-z_]\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex ModulePattern();

    [GeneratedRegex(@"\bpackage\s+(?:(?:automatic|static)\s+)?(?<name>[A-Za-z_]\w*)\s*;(?<body>.*?)\bendpackage\b", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Package();

    [GeneratedRegex(@"\b(?<word>function|task)\b.*?\bend\k<word>\b", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Function();

    [GeneratedRegex(@"\bimport\b[^;]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImportBefore();

    [GeneratedRegex(@"\b(?:input|output|inout|ref)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Direction();

    [GeneratedRegex(@"(?<=\A|[;\s])(?<port>(?:input|output|inout)\b[^;]*);", RegexOptions.CultureInvariant)]
    private static partial Regex BodyPort();

    [GeneratedRegex(@"(?<=\A|[;\s])(?<parameter>(?:parameter|localparam)\b[^;]*);", RegexOptions.CultureInvariant)]
    private static partial Regex BodyParameter();

    [GeneratedRegex(@"\A\s*(?:(?<direction>input|output|inout|ref)\b\s*)?(?<types>(?:(?:wire|reg|logic|bit|tri|tri0|tri1|wand|wor|uwire|var|signed|unsigned|integer|int|byte|shortint|longint|time|real|shortreal|realtime)\b\s*)*)(?<range>(?:\[[^\[\]]*(?:\[[^\[\]]*\][^\[\]]*)*\]\s*)*)(?<name>[A-Za-z_]\w*)\s*(?<array>\[.*\]\s*)?(?:=.*)?\z", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Port();

    [GeneratedRegex(@"\A\s*(?:(?<kind>parameter|localparam)\b\s*)?(?<type>(?:(?:type|string|logic|bit|reg|signed|unsigned|integer|int|byte|shortint|longint|time|real|shortreal|realtime)\b\s*)*)(?<range>(?:\[[^\]]*\]\s*)*)(?<name>[A-Za-z_]\w*)\s*(?<array>\[.*\]\s*)?(?:(?<equals>=)(?<value>.*))?\z", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Parameter();
}
