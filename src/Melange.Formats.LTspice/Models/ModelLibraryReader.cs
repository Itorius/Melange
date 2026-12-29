using System.Text.RegularExpressions;

namespace Melange.Formats.LTspice.Models;

/// <summary>A parameter of a subcircuit and its default, as written.</summary>
public sealed record SubcircuitParameter(string Name, string Default);

/// <summary>One <c>.subckt</c> of a model file.</summary>
/// <param name="Name">The name, as written.</param>
/// <param name="Nodes">Its nodes, in the order an <c>X</c> line gives them.</param>
/// <param name="Parameters">The parameters it can be given.</param>
public sealed record SubcircuitEntry(string Name, IReadOnlyList<string> Nodes, IReadOnlyList<SubcircuitParameter> Parameters)
{
    /// <summary>What the comments next to the <c>.subckt</c> line call each node; null when they do not say, or not for every node.</summary>
    public IReadOnlyList<string>? NodeLabels { get; init; }

    /// <summary>Its text in the file, with the comments before it.</summary>
    public string Text { get; init; } = "";

    /// <summary>The names it gives a meaning of its own: its parameters, and the subcircuits, models and functions inside it.</summary>
    public IReadOnlyList<string> Inner { get; init; } = [];

    /// <summary>The names of the subcircuits its <c>X</c> lines use.</summary>
    public IReadOnlyList<string> Uses { get; init; } = [];

    /// <summary>
    /// The type of the model of its first transistor (<c>NMOS</c>, <c>PMOS</c>, <c>NPN</c>, <c>PNP</c>); null when it has none,
    /// or one whose model is not in the file.
    /// </summary>
    public string? TransistorType { get; init; }

    /// <summary>Why LTspice cannot simulate it; null when nothing speaks against it.</summary>
    public string? Unsupported { get; init; }
}

/// <summary>A definition that others in the file can refer to: a model, or a <c>.param</c> or <c>.func</c> outside of any subcircuit.</summary>
/// <param name="Names">What it defines; a <c>.param</c> can have several.</param>
/// <param name="Text">Its lines in the file.</param>
public sealed record SharedDefinition(IReadOnlyList<string> Names, string Text);

/// <summary>What a SPICE model file has to offer.</summary>
/// <param name="Subcircuits">The subcircuits that are not inside another one.</param>
/// <param name="Models">The <c>.model</c>s that are not inside a subcircuit.</param>
/// <param name="Includes">The files it loads with <c>.lib</c> and <c>.include</c>, as written.</param>
/// <param name="Shared">The models, parameters and functions that are not inside a subcircuit.</param>
/// <param name="Defined">The names of all its subcircuits, also of those inside another one.</param>
/// <param name="IsEncrypted">The whole file is encrypted, and only the simulator can read it. It has the subcircuits that its header names.</param>
public sealed record ModelLibrary(
    IReadOnlyList<SubcircuitEntry> Subcircuits,
    IReadOnlyList<ModelEntry> Models,
    IReadOnlyList<string> Includes,
    IReadOnlyList<SharedDefinition> Shared,
    IReadOnlySet<string> Defined,
    bool IsEncrypted = false);

/// <summary>
/// Reads the model files that manufacturers publish (<c>.lib</c>, <c>.mod</c>, <c>.sub</c>, ...): which subcircuits and
/// models there are, with their pins and parameters. The circuits inside are left to the simulator.
/// </summary>
public static partial class ModelLibraryReader
{
    public const string EncryptedReason = "it is encrypted for another simulator";
    public const string DigitalReason = "it is made of PSpice's digital parts, which LTspice does not have";
    public const string OtherSimulatorReason = "its parameters are in braces, which LTspice cannot read";
    public const string SectionReason = "it is in a section of the file (.lib … .endl), which cannot be chosen yet";
    public const string UnclosedReason = "its .ends is missing";

    public static ModelLibrary Read(string text, string file)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(file);
        var defined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (EncryptedFile().IsMatch(text))
        {
            return Encrypted(text);
        }

        var raw = text.ReplaceLineEndings("\n").Split('\n');
        var lines = Lines(raw);
        var shared = new List<SharedDefinition>();
        var subcircuits = new List<(SubcircuitEntry Entry, string? TransistorModel, Dictionary<string, string> Models)>();
        var models = new List<ModelEntry>();
        var includes = new List<string>();
        var hasSections = lines.Exists(l => !l.IsComment && l.Text.StartsWith(".endl", StringComparison.OrdinalIgnoreCase));
        var inSection = false;
        Open? open = null;
        var depth = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var (line, isComment, start, end) = lines[i];
            if (isComment)
            {
                continue;
            }

            // PSpice writes the start of an encrypted part as a statement of its own.
            if (line.StartsWith("$CDNENCSTART", StringComparison.OrdinalIgnoreCase))
            {
                if (open is not null)
                {
                    open.Unsupported ??= EncryptedReason;
                }
            }
            else if (line[0] == '.')
            {
                var word = FirstWord(line);
                if (Is(word, ".subckt"))
                {
                    var header = Header(line);
                    if (header is not null)
                    {
                        defined.Add(header.Name);
                        if (depth == 1)
                        {
                            open!.Inner.Add(header.Name);
                        }
                    }

                    if (depth++ == 0)
                    {
                        open = new Open(header, CommentsAt(lines, i), FirstComment(lines, i)) { Unsupported = inSection ? SectionReason : null };
                    }
                }
                else if (Is(word, ".ends") && depth > 0)
                {
                    if (--depth == 0)
                    {
                        Close(open!, end);
                        open = null;
                    }
                }
                else if (Is(word, ".model") && ModelFileReader.Parse(line, file) is { } model)
                {
                    if (depth > 0)
                    {
                        open!.Models.TryAdd(model.Name, model.DeviceType);
                        if (depth == 1)
                        {
                            open.Inner.Add(model.Name);
                        }
                    }
                    else if (!inSection)
                    {
                        models.Add(model);
                        shared.Add(new SharedDefinition([model.Name], TextOf(start, end)));
                    }
                }
                else if (Is(word, ".param") || Is(word, ".params") || Is(word, ".func"))
                {
                    var names = (Is(word, ".func") ? Function() : Defines()).Matches(line).Select(m => m.Groups[1].Value).ToList();
                    if (depth == 1)
                    {
                        open!.Inner.AddRange(names);
                    }
                    else if (depth == 0 && !inSection)
                    {
                        shared.Add(new SharedDefinition(names, TextOf(start, end)));
                    }
                }
                else if (Is(word, ".endl"))
                {
                    inSection = false;
                }
                else if (Is(word, ".lib") || Is(word, ".inc") || Is(word, ".include"))
                {
                    var argument = line[word.Length..].Trim();
                    if (hasSections && Is(word, ".lib") && SectionName().IsMatch(argument))
                    {
                        inSection = true;
                    }
                    else if (argument.Length > 0)
                    {
                        includes.Add(FileOf(argument));
                    }
                }
            }
            else if (open is not null)
            {
                open.Add(line);
            }
        }

        if (open is not null)
        {
            open.Unsupported ??= UnclosedReason;
            Close(open, raw.Length - 1);
        }

        var global = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models)
        {
            global.TryAdd(model.Name, model.DeviceType);
        }

        return new ModelLibrary(
            [.. subcircuits.Select(s => s.Entry with { TransistorType = s.TransistorModel is null ? null : s.Models.GetValueOrDefault(s.TransistorModel) ?? global.GetValueOrDefault(s.TransistorModel) })
                .DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase)],
            [.. models.DistinctBy(m => m.Name, StringComparer.OrdinalIgnoreCase)],
            [.. includes.Distinct(StringComparer.OrdinalIgnoreCase)],
            shared,
            defined);

        string TextOf(int first, int last) => string.Join('\n', raw[first..(last + 1)].Select(l => l.TrimEnd()));

        void Close(Open made, int last)
        {
            if (made.Header is { } entry)
            {
                subcircuits.Add((entry with
                {
                    NodeLabels = NodeLabels.Find(entry.Nodes, made.Comments.Before, made.Comments.After),
                    Text = TextOf(made.Start, last),
                    Inner = [.. made.Inner.Concat(entry.Parameters.Select(p => p.Name)).Distinct(StringComparer.OrdinalIgnoreCase)],
                    Uses = [.. made.Uses.Distinct(StringComparer.OrdinalIgnoreCase)],
                    Unsupported = entry.Unsupported ?? made.Unsupported,
                }, made.TransistorModel, made.Models));
            }
        }
    }

    /// <summary>A subcircuit while its lines are read.</summary>
    private sealed class Open(SubcircuitEntry? header, (IReadOnlyList<string> Before, IReadOnlyList<string> After) comments, int start)
    {
        /// <summary>The line in the file where its text starts.</summary>
        public int Start { get; } = start;

        public List<string> Inner { get; } = [];

        public SubcircuitEntry? Header { get; } = header;

        public (IReadOnlyList<string> Before, IReadOnlyList<string> After) Comments { get; } = comments;

        public Dictionary<string, string> Models { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Uses { get; } = [];

        public string? TransistorModel { get; private set; }

        public string? Unsupported { get; set; }

        public void Add(string line)
        {
            switch (char.ToUpperInvariant(line[0]))
            {
                case 'X':
                    // The name is the last word before the parameters.
                    var words = Words(WithoutParameters(line));
                    if (words.Length > 1 && words[^1][0] is not ('{' or '}'))
                    {
                        Uses.Add(words[^1]);
                    }

                    break;
                case 'M' when TransistorModel is null && Words(line) is { Length: > 5 } mosfet:
                    TransistorModel = mosfet[5];
                    break;
                case 'Q' when TransistorModel is null:
                    // Three nodes, or four with the substrate; then the model, which starts with a letter more often than a node does.
                    var transistor = Words(line);
                    TransistorModel = transistor.Length > 5 && !char.IsAsciiDigit(transistor[5][0]) && transistor[5][0] is not ('{' or '[') && !transistor[5].Contains('=', StringComparison.Ordinal)
                        ? transistor[5]
                        : transistor.Length > 4 ? transistor[4] : null;
                    break;
                case 'U' when DigitalPart().IsMatch(line):
                    Unsupported ??= DigitalReason;
                    break;
            }
        }
    }

    /// <summary>
    /// An encrypted file starts with comments that anyone can read. Some manufacturers put the <c>.subckt</c> line there, so
    /// that the part can be used: <c>*.SUBCKT NAME 1 2 3</c>, with what the nodes are.
    /// </summary>
    private static ModelLibrary Encrypted(string text)
    {
        var header = text.ReplaceLineEndings("\n").Split('\n').TakeWhile(l => l.StartsWith('*') && !EncryptedStart().IsMatch(l)).Select(l => l.TrimEnd().Replace('\t', ' ')).ToList();
        var subcircuits = new List<SubcircuitEntry>();
        foreach (var line in header)
        {
            if (line.AsSpan(1).TrimStart().StartsWith(".subckt ", StringComparison.OrdinalIgnoreCase) && Header(line[1..].Trim()) is { Nodes.Count: > 0 } entry)
            {
                subcircuits.Add(entry with { NodeLabels = NodeLabels.Find(entry.Nodes, [.. header.Where(l => l != line)], []) });
            }
        }

        subcircuits = [.. subcircuits.DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase)];
        return new ModelLibrary(subcircuits, [], [], [], subcircuits.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase), IsEncrypted: true);
    }

    /// <summary>The name, nodes and parameters of a <c>.subckt</c> line; null when it has no name.</summary>
    private static SubcircuitEntry? Header(string line)
    {
        var text = Assignment().Replace(line, "=");
        if (text.IndexOf(" $ ", StringComparison.Ordinal) is > 0 and var comment)
        {
            text = text[..comment];
        }

        var words = HeaderWord().Matches(text).Select(m => m.Value).ToList();
        if (words.Count < 2)
        {
            return null;
        }

        var nodes = new List<string>();
        var parameters = new List<SubcircuitParameter>();
        var inNodes = true;
        string? unsupported = null;
        foreach (var word in words.Skip(2))
        {
            if (Is(word, "params:") || Is(word, "param:"))
            {
                inNodes = false;
            }
            else if (Is(word, "optional:"))
            {
                // Nodes that need not be given, which only PSpice's digital models have.
                inNodes = false;
                unsupported = DigitalReason;
            }
            else if (word[0] == '{')
            {
                // ".subckt NAME 1 2 {A=1 B=2}" is Micro-Cap's.
                inNodes = false;
                unsupported ??= OtherSimulatorReason;
            }
            else if (word.IndexOf('=', StringComparison.Ordinal) is > 0 and var equals)
            {
                inNodes = false;
                var (name, value) = (word[..equals], word[(equals + 1)..]);
                if (unsupported is null && parameters.TrueForAll(p => !Is(p.Name, name)))
                {
                    parameters.Add(new SubcircuitParameter(name, value));
                }
            }
            else if (inNodes && word.Trim('(', ')', ',') is { Length: > 0 } node)
            {
                nodes.Add(node);
            }
        }

        return new SubcircuitEntry(words[1], nodes, parameters) { Unsupported = unsupported };
    }

    /// <summary>The comments right before a line, and right after it.</summary>
    private static (IReadOnlyList<string> Before, IReadOnlyList<string> After) CommentsAt(List<Line> lines, int index)
    {
        const int Most = 60;
        var first = index;
        while (first > 0 && index - first < Most && lines[first - 1].IsComment)
        {
            first--;
        }

        var last = index;
        while (last + 1 < lines.Count && last - index < Most && lines[last + 1].IsComment)
        {
            last++;
        }

        return ([.. lines[first..index].Select(l => l.Text)], [.. lines[(index + 1)..(last + 1)].Select(l => l.Text)]);
    }

    /// <summary>Where the comments right before a line start, or the line itself.</summary>
    private static int FirstComment(List<Line> lines, int index)
    {
        var first = index;
        while (first > 0 && lines[first - 1].IsComment)
        {
            first--;
        }

        return lines[first].Start;
    }

    /// <summary>A comment, or a statement; <paramref name="Start"/> and <paramref name="End"/> are its lines in the file.</summary>
    private readonly record struct Line(string Text, bool IsComment, int Start, int End);

    /// <summary>Comments, and statements with their continuation lines joined and what follows a semicolon taken off.</summary>
    private static List<Line> Lines(string[] file)
    {
        var lines = new List<Line>();
        var parts = new List<string>();
        var statement = -1;
        for (var number = 0; number < file.Length; number++)
        {
            var raw = file[number];
            var line = raw.AsSpan().Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] is '*' or ';')
            {
                // The columns count, so only the end is trimmed.
                lines.Add(new Line(raw.TrimEnd().Replace('\t', ' '), true, number, number));
                continue;
            }

            if (line.IndexOf(';') is >= 0 and var comment)
            {
                line = line[..comment].TrimEnd();
                if (line.Length == 0)
                {
                    continue;
                }
            }

            if (line[0] == '+' && statement >= 0)
            {
                parts.Add(line[1..].Trim().ToString());
                lines[statement] = lines[statement] with { End = number };
                continue;
            }

            Flush();
            statement = lines.Count;
            lines.Add(new Line(line.ToString(), false, number, number));
        }

        Flush();
        return lines;

        void Flush()
        {
            if (parts.Count > 0)
            {
                lines[statement] = lines[statement] with { Text = lines[statement].Text + ' ' + string.Join(' ', parts) };
                parts.Clear();
            }
        }
    }

    /// <summary>An <c>X</c> line up to its parameters, which start with <c>PARAMS:</c> or the first assignment.</summary>
    private static string WithoutParameters(string line)
    {
        var text = Assignment().Replace(line, "=");
        var parameters = Parameters().Match(text);
        return parameters.Success ? text[..parameters.Index] : text;
    }

    private static string FileOf(string argument) =>
        argument[0] is '"' or '\'' && argument.IndexOf(argument[0], 1) is > 0 and var end ? argument[1..end] : argument;

    private static string[] Words(string text) => text.Split([' ', '\t', '(', ')', ','], StringSplitOptions.RemoveEmptyEntries);

    private static string FirstWord(string text)
    {
        var end = text.AsSpan().IndexOfAny(' ', '\t');
        return end < 0 ? text : text[..end];
    }

    private static bool Is(string word, string other) => word.Equals(other, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A\s*\*?\s*LTspice Encrypted File", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EncryptedFile();

    [GeneratedRegex(@"^\*\s*Begin:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EncryptedStart();

    [GeneratedRegex(@"^[A-Za-z_]\w*$", RegexOptions.CultureInvariant)]
    private static partial Regex SectionName();

    [GeneratedRegex(@"\s*=\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Assignment();

    [GeneratedRegex(@"\s(params?:|[^\s=]+=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Parameters();

    // Every name of ".param a=1 b={a*2}", but not a comparison in an expression.
    [GeneratedRegex(@"[\s,](\w+)\s*=(?!=)", RegexOptions.CultureInvariant)]
    private static partial Regex Defines();

    [GeneratedRegex(@"^\.func\s+(\w+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Function();

    // A word, whose value can be an expression in braces or quotes with spaces.
    [GeneratedRegex(@"(?:\{[^}]*\}|""[^""]*""|'[^']*'|[^\s{""'])+", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderWord();

    // PSpice's digital primitives: "U1 NAND(2) DPWR DGND ...", "U2 INV DPWR DGND ...", "U3 PINDLY(...)".
    [GeneratedRegex(@"^U\S*\s+[A-Za-z]\w*\s*(\([\d\s,]+\)|\s+\$?\w*D?PWR\b|\s+\$G_)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DigitalPart();
}
