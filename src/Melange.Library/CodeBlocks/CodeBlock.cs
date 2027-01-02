using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Core.Units;

namespace Melange.Library.CodeBlocks;

/// <summary>A pin of a code block.</summary>
/// <param name="Name">What the source calls it.</param>
/// <param name="Width">How many nets the bus has; null for a single pin.</param>
/// <param name="IsOutput">Whether the block sets it.</param>
public sealed record CodePin(string Name, int? Width, bool IsOutput)
{
    /// <summary>How the source writes its width, such as <c>[WIDTH-1:0]</c>, when a parameter that each block can set decides that; else null.</summary>
    public string? Range { get; init; }
}

/// <summary>A parameter of a code block.</summary>
/// <param name="Name">What the source calls it.</param>
/// <param name="Default">The value in the source, in Melange's notation; null when it is not a plain number.</param>
/// <param name="Description">The comment behind it.</param>
public sealed record CodeParameter(string Name, string? Default, string Description);

/// <summary>Something wrong with the source of a block.</summary>
/// <param name="Message">What it is, in a sentence.</param>
/// <param name="Line">The line, from 1.</param>
public sealed record CodeProblem(string Message, int Line);

/// <summary>
/// A block whose behavior is a source file (docs/architecture/03-schematic-model.md, "Code blocks"): the struct of a C++ file that derives from
/// <c>melange::Block</c>, or the module of a Verilog file. Its pins and parameters are read from the text, so that the block is there without a compiler. The code that
/// <see cref="FilesToCompile"/> adds uses them by name, so a compiler finds what was read wrong.
/// </summary>
public sealed partial class CodeBlock
{
    /// <summary>The header that sources include. Blocks are built with Melange's own, whatever is in the project.</summary>
    public const string HeaderName = "melange.h";

    /// <summary>The file to compile; it includes the source.</summary>
    public const string EntryName = "melange_entry.cpp";

    private const string HostName = "melange_host.h";

    /// <summary>The most nets that a bus of a block has, as its number is one of 64 bits.</summary>
    public const int MaxWidth = 64;

    /// <summary>Starts the names of parameters that are Melange's own.</summary>
    public const string ReservedPrefix = "logic_";

    private static readonly string[] CppExtensions = [".cpp", ".cc", ".cxx", ".c"];

    private CodeBlock(string file, string type, ImmutableArray<CodePin> pins, ImmutableArray<CodeParameter> parameters, string description, ImmutableArray<CodeFile> files, ImmutableArray<CodeProblem> problems)
    {
        File = file;
        Type = type;
        Pins = pins;
        Parameters = parameters;
        Description = description;
        Files = files;
        Problems = problems;
    }

    /// <summary>The source, by its name in <c>library/code</c>.</summary>
    public string File { get; }

    /// <summary>The struct or module that is the block.</summary>
    public string Type { get; }

    /// <summary>The pins, in the order of the source.</summary>
    public ImmutableArray<CodePin> Pins { get; }

    /// <summary>The parameters, in the order of the source.</summary>
    public ImmutableArray<CodeParameter> Parameters { get; }

    /// <summary>The first line of the comment above it; empty when there is none.</summary>
    public string Description { get; }

    /// <summary>The source, and the project's files that it includes or uses modules of.</summary>
    public ImmutableArray<CodeFile> Files { get; }

    /// <summary>Why it cannot run.</summary>
    public ImmutableArray<CodeProblem> Problems { get; }

    /// <summary>The header for sources, as it is written beside them so that an editor knows it.</summary>
    public static string Header { get; } = Resource(HeaderName);

    /// <summary>Whether a file can be the source of a block. Files in folders, and headers, are for others to include.</summary>
    public static bool IsSourceName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return !name.Contains('/', StringComparison.Ordinal) && (CppExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) || IsVerilogName(name));
    }

    /// <summary>The source of a new block in C++.</summary>
    public static string Template(string type) => $$"""
        #include "melange.h"

        // Counts the clock up to a limit, and starts again.
        struct {{type}} : melange::Block
        {
            // The pins and parameters of the block on the schematic.
            Input clk;
            Input reset;
            OutputBus<4> count;
            Output full;
            Parameter limit = 10;  // How far it counts

            // Any other member is state. Each block on the schematic has its own.
            int value = 0;

            // Called when an input changed.
            void changed() override
            {
                if (reset)
                    value = 0;
                else if (clk.rose())
                    value = value + 1 < limit ? value + 1 : 0;

                count = value;
                full = value + 1 >= limit;
            }

            // There are two more, if the block needs them:
            //   void start() override  is called once at the beginning
            //   void wake() override   is called a while after wakeAfter(1e-6)
        };

        """.ReplaceLineEndings("\n");

    /// <summary>Reads the block of a source; null when it has none.</summary>
    /// <param name="file">The source.</param>
    /// <param name="others">The files it can include.</param>
    public static CodeBlock? Read(CodeFile file, IEnumerable<CodeFile> others)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(others);
        if (IsVerilogName(file.Name))
        {
            return ReadVerilog(file, [.. others], ImmutableDictionary<string, string>.Empty);
        }

        var text = file.Text.ReplaceLineEndings("\n");
        var code = Blank(text);
        if (Struct().Match(code) is not { Success: true } found)
        {
            return null;
        }

        var pins = ImmutableArray.CreateBuilder<CodePin>();
        var parameters = ImmutableArray.CreateBuilder<CodeParameter>();
        var problems = ImmutableArray.CreateBuilder<CodeProblem>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var start = found.Index + found.Length;
        foreach (Match member in Member().Matches(TopLevel(code, start)))
        {
            var line = code.AsSpan(0, start + member.Groups["kind"].Index).Count('\n') + 1;
            var kind = member.Groups["kind"].Value;
            int? width = null;
            if (kind.EndsWith("Bus", StringComparison.Ordinal))
            {
                if (!int.TryParse(member.Groups["width"].ValueSpan.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var nets) || nets is < 1 or > MaxWidth)
                {
                    problems.Add(new($"The width of a bus has to be a number from 1 to {MaxWidth}, as in {kind}<8>.", line));
                    continue;
                }

                width = nets;
            }

            foreach (var declared in Split(member.Groups["names"].Value))
            {
                if (Declared().Match(declared) is not { Success: true } one)
                {
                    problems.Add(new($"\"{kind} {declared.Trim()}\" can't be read as a {(kind == "Parameter" ? "parameter" : "pin")}. Write it as {(kind == "Parameter" ? "Parameter gain = 1;" : $"{kind}{(width is null ? "" : "<8>")} name;")}", line));
                    continue;
                }

                var name = one.Groups["name"].Value;
                if (!names.Add(name))
                {
                    problems.Add(new($"Two pins or parameters are called {name}. Upper and lower case count as the same.", line));
                }
                else if (name.StartsWith(ReservedPrefix, StringComparison.OrdinalIgnoreCase) || (kind == "Parameter" && name.Equals(ComponentDefinition.PrefixProperty, StringComparison.OrdinalIgnoreCase)))
                {
                    problems.Add(new($"The name {name} is taken by Melange.", line));
                }
                else if (kind == "Parameter")
                {
                    parameters.Add(new(name, Number(one.Groups["value"].Value), CommentOn(text, code, line)));
                }
                else
                {
                    pins.Add(new(name, width, kind.StartsWith("Output", StringComparison.Ordinal)));
                }
            }
        }

        if (pins.Count == 0 && problems.Count == 0)
        {
            problems.Add(new($"{found.Groups["name"].Value} has no pins. Declare one, such as: Input clk;", code.AsSpan(0, found.Index).Count('\n') + 1));
        }

        return new(file.Name, found.Groups["name"].Value, pins.ToImmutable(), parameters.ToImmutable(), DescriptionAbove(text, found.Groups["struct"].Index), WithIncluded(file, others), problems.ToImmutable());
    }

    /// <summary>All that the compiler needs: the source with what it includes, Melange's headers, and <see cref="EntryName"/>.</summary>
    public ImmutableArray<CodeFile> FilesToCompile() =>
    [
        .. Files.Where(f => !new[] { HeaderName, HostName, VerilogHostName, ModelName, EntryName }.Contains(f.Name, StringComparer.OrdinalIgnoreCase)),
        new(HeaderName, Header),
        new(HostName, Resource(HostName)),
        .. IsVerilog ? new[] { new CodeFile(VerilogHostName, Resource(VerilogHostName)) } : [],
        new(EntryName, Entry()),
    ];

    /// <summary>The parameters that the built block can still be given.</summary>
    public ImmutableArray<CodeParameter> RunParameters => IsVerilog ? [] : Parameters;

    /// <summary>Connects the struct to the nets of the block, which are numbered in the order of its pins, each bus with its highest bit first.</summary>
    private string Entry()
    {
        var (inputs, outputs) = (Pins.Where(p => !p.IsOutput).ToList(), Pins.Where(p => p.IsOutput).ToList());
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $$"""
            // Written by Melange: connects the block to the pins it has on the schematic.
            {{(IsVerilog ? VerilogPins() : $"#include \"{HeaderName}\"\n#include \"{File}\"\n#include \"{HostName}\"\n")}}
            namespace {

            struct MelangePins {
                using Block = {{(IsVerilog ? VerilogType : $"::{Type}")}};
                static constexpr unsigned int inputs = {{inputs.Count}}, outputs = {{outputs.Count}}, parameters = {{RunParameters.Length}};
                static constexpr unsigned int inputBits = {{inputs.Sum(p => p.Width ?? 1)}}, outputBits = {{outputs.Sum(p => p.Width ?? 1)}};
                static constexpr unsigned short inputOf[] = { {{Bits(inputs, (pin, _) => pin)}} };
                static constexpr unsigned short inputPlaceOf[] = { {{Bits(inputs, (_, place) => place)}} };
                static constexpr unsigned short outputOf[] = { {{Bits(outputs, (pin, _) => pin)}} };
                static constexpr unsigned short outputPlaceOf[] = { {{Bits(outputs, (_, place) => place)}} };

                static bool setInputs(Block& block, const std::uint64_t* value)
                {
                    (void)block, (void)value;
                    bool isNew = false;

            """);
        foreach (var (i, pin) in inputs.Index())
        {
            text.Append(CultureInfo.InvariantCulture, $"        melange::Access::set<{pin.Width ?? 1}>(block.{Member(pin)}, value[{i}], isNew);\n");
        }

        text.Append("        return isNew;\n    }\n\n    static void settle(Block& block)\n    {\n        (void)block;\n");
        foreach (var pin in inputs)
        {
            text.Append(CultureInfo.InvariantCulture, $"        melange::Access::settle(block.{Member(pin)});\n");
        }

        text.Append("    }\n\n    static void getOutputs(const Block& block, std::uint64_t* value)\n    {\n        (void)block, (void)value;\n");
        foreach (var (i, pin) in outputs.Index())
        {
            text.Append(CultureInfo.InvariantCulture, $"        value[{i}] = melange::Access::get<{pin.Width ?? 1}>(block.{Member(pin)});\n");
        }

        text.Append("    }\n\n    static void setParameter(Block& block, unsigned int index, double value)\n    {\n        (void)block, (void)value;\n        switch (index) {\n");
        foreach (var (i, parameter) in RunParameters.Index())
        {
            text.Append(CultureInfo.InvariantCulture, $"        case {i}: melange::Access::set(block.{parameter.Name}, value); break;\n");
        }

        return text.Append("        }\n    }\n};\n\n}  // namespace\n\nMELANGE_BLOCK(MelangePins)\n").ToString().ReplaceLineEndings("\n");

        // An array cannot be empty.
        static string Bits(List<CodePin> pins, Func<int, int, int> number) =>
            string.Join(", ", pins.SelectMany((p, i) => Enumerable.Range(0, p.Width ?? 1).Select(bit => number(i, (p.Width ?? 1) - 1 - bit))).DefaultIfEmpty(0));
    }

    private static ImmutableArray<CodeFile> WithIncluded(CodeFile file, IEnumerable<CodeFile> others)
    {
        var known = others.DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var found = new List<CodeFile> { file };
        for (var i = 0; i < found.Count; i++)
        {
            var folder = found[i].Name[..(found[i].Name.LastIndexOf('/') + 1)];
            foreach (Match include in Include().Matches(found[i].Text))
            {
                if (new[] { folder, "" }.Select(f => known.GetValueOrDefault(Normalize(f + include.Groups["file"].Value))).FirstOrDefault(f => f is not null) is { } included
                    && !found.Exists(f => f.Name == included.Name))
                {
                    found.Add(included);
                }
            }
        }

        return [.. found];
    }

    private static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/').Where(p => p is not ("" or ".")))
        {
            if (part == ".." && parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>The text with spaces for comments and what is in quotes, so that every character stays at its place.</summary>
    private static string Blank(string text) => Comment().Replace(text, m => string.Create(m.Length, m.Value, (span, value) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            span[i] = value[i] == '\n' ? '\n' : ' ';
        }
    }));

    /// <summary>The body of the struct that starts at <paramref name="start"/>, without what is in further braces, such as functions.</summary>
    private static string TopLevel(string code, int start)
    {
        var body = new StringBuilder();
        var depth = 0;
        for (var i = start; i < code.Length && depth >= 0; i++)
        {
            depth += code[i] switch { '{' => 1, '}' => -1, _ => 0 };

            // A function ends here like a declaration does. That of "Parameter gain{1};" is over at the semicolon.
            body.Append(code[i] == '\n' ? '\n' : depth > 0 ? (code[i] == '{' ? '{' : ' ') : code[i]);
        }

        return body.ToString();
    }

    private static IEnumerable<string> Split(string names)
    {
        var (depth, from) = (0, 0);
        for (var i = 0; i < names.Length; i++)
        {
            depth += names[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (names[i] == ',' && depth == 0)
            {
                yield return names[from..i];
                from = i + 1;
            }
        }

        yield return names[from..];
    }

    /// <summary>A number of C++ in Melange's notation; null for an expression.</summary>
    private static string? Number(string value) =>
        double.TryParse(value.Replace("'", "", StringComparison.Ordinal).Trim().TrimEnd('f', 'F', 'l', 'L', 'u', 'U'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? EngineeringNotation.FormatDisplay(number)
            : null;

    private static string CommentOn(string text, string code, int line)
    {
        var (written, blank) = (text.Split('\n')[line - 1], code.Split('\n')[line - 1]);
        var end = blank.TrimEnd().Length;
        return end < written.Length && written[end..].Trim() is ['/', '/' or '*', ..] comment ? Plain(comment) : "";
    }

    private static string DescriptionAbove(string text, int index)
    {
        var lines = text[..index].Split('\n')[..^1];
        var comment = lines.Reverse().TakeWhile(l => l.TrimStart().StartsWith("//", StringComparison.Ordinal)).LastOrDefault();
        return comment is null ? "" : Plain(comment).TrimEnd('.');
    }

    private static string Plain(string comment) => comment.Trim().TrimStart('/', '*', '<', '!').TrimEnd('/', '*').Trim();

    private static string Resource(string name)
    {
        using var stream = typeof(CodeBlock).Assembly.GetManifestResourceStream($"Melange.Library.CodeBlocks.{name}")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    [GeneratedRegex(@"//[^\n]*|/\*(?s:.*?)\*/|""(?:[^""\\\n]|\\.)*""|(?<![0-9a-fA-F])'(?:[^'\\\n]|\\.)+'", RegexOptions.CultureInvariant)]
    private static partial Regex Comment();

    [GeneratedRegex(@"(?<struct>\b(?:struct|class))\s+(?<name>[A-Za-z_]\w*)\s*(?:final\s*)?:\s*(?:public\s+)?(?:::\s*)?(?:melange\s*::\s*)?Block\s*\{", RegexOptions.CultureInvariant)]
    private static partial Regex Struct();

    [GeneratedRegex(@"(?<=\A|[;{}:])\s*(?:melange\s*::\s*)?(?<kind>InputBus|OutputBus|Input|Output|Parameter)\b\s*(?:<(?<width>[^<>;]*)>)?\s*(?<names>[A-Za-z_][^;]*);", RegexOptions.CultureInvariant)]
    private static partial Regex Member();

    [GeneratedRegex(@"\A\s*(?<name>[A-Za-z_]\w*)\s*(?:=\s*(?<value>[^{}]+?)\s*|\{.*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Declared();

    [GeneratedRegex(@"^[ \t]*#[ \t]*include[ \t]*[""<](?<file>[^"">\n]+)["">]", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Include();
}
