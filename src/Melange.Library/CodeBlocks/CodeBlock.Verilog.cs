using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Melange.Core;
using Melange.Core.Units;

namespace Melange.Library.CodeBlocks;

/// <summary>
/// Blocks in Verilog. Verilator makes a C++ class of the module, with the values of its parameters in it, and <c>melange_verilog.h</c> runs that as a
/// block. So a parameter is part of what is built, and a pin can be as wide as a parameter says.
/// </summary>
public sealed partial class CodeBlock
{
    /// <summary>The C++ class that Verilator has to write for the module.</summary>
    public const string ModelClass = "Vmelange";

    /// <summary>The header that has to include what Verilator wrote. It also defines <see cref="PinMacro"/> of each pin, as Verilator can call it otherwise.</summary>
    public const string ModelName = "melange_model.h";

    /// <summary>Starts the names of the macros, which end with the place of the pin.</summary>
    public const string PinMacro = "MELANGE_PIN_";

    private const string VerilogHostName = "melange_verilog.h";
    private const string VerilogType = "melange::VerilogBlock<MelangeModule, " + ModelClass + ">";

    private static readonly string[] VerilogExtensions = [".v", ".sv"];

    private Func<IReadOnlyDictionary<string, string>, CodeBlock>? _withValues;

    /// <summary>Whether the source is Verilog.</summary>
    public bool IsVerilog => IsVerilogName(File);

    /// <summary>What a Verilog block is built with: <c>WIDTH=8</c> for each parameter that has another value than in the source.</summary>
    public ImmutableArray<string> Settings { get; private init; } = [];

    /// <summary>The files to give to Verilator, in an order in which packages come before what uses them. The others are included.</summary>
    public ImmutableArray<string> VerilogSources { get; private init; } = [];

    /// <summary>Whether a file is Verilog by its name.</summary>
    public static bool IsVerilogName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return VerilogExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The source of a new block in Verilog.</summary>
    public static string VerilogTemplate(string module) => $$"""
        // Counts the clock up to a limit, and starts again.
        module {{module}} #(
            parameter WIDTH = 4,     // Bits of the number
            parameter LIMIT = 10     // How far it counts
        ) (
            input                  clk,
            input                  reset,
            output reg [WIDTH-1:0] count,
            output                 full
        );

        // Everything starts as 0, unless an initial block says something else.
        assign full = count == LIMIT - 1;

        always @(posedge clk or posedge reset)
            if (reset)
                count <= 0;
            else if (full)
                count <= 0;
            else
                count <= count + 1'b1;

        endmodule

        """.ReplaceLineEndings("\n");

    /// <summary>The block with the values that a part has: for Verilog they are built in, and say how wide its pins are. Others stay as they are.</summary>
    /// <param name="values">The values, in Melange's notation.</param>
    public CodeBlock With(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return _withValues?.Invoke(values) ?? this;
    }

    private string Member(CodePin pin) => IsVerilog ? string.Create(CultureInfo.InvariantCulture, $"pin{Pins.IndexOf(pin)}") : pin.Name;

    /// <summary>The pins of the module as a block has them.</summary>
    private string VerilogPins()
    {
        var text = new StringBuilder($"#include \"{VerilogHostName}\"\n#include \"{ModelName}\"\n\nnamespace {{\n\nstruct MelangeModule : melange::Block {{\n");
        foreach (var pin in Pins)
        {
            text.Append(CultureInfo.InvariantCulture, $"    {(pin.IsOutput ? "Output" : "Input")}Bus<{pin.Width ?? 1}> {Member(pin)};\n");
        }

        Give("toModel", "Model& model) const", false, (member, macro) => $"model.{macro} = {member}.value();");
        Give("fromModel", "const Model& model)", true, (member, macro) => $"{member} = model.{macro};");
        return text.Append("};\n\n}  // namespace\n").ToString();

        void Give(string name, string rest, bool outputs, Func<string, string, string> line)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n    template <class Model> void {name}({rest}\n    {{\n        (void)model;\n");
            foreach (var (i, pin) in Pins.Index().Where(p => p.Item.IsOutput == outputs))
            {
                text.Append(CultureInfo.InvariantCulture, $"        {line(Member(pin), $"{PinMacro}{i}")}\n");
            }

            text.Append("    }\n");
        }
    }

    private static CodeBlock? ReadVerilog(CodeFile file, ImmutableArray<CodeFile> others, IReadOnlyDictionary<string, string> values)
    {
        var (files, sources) = UsedBy(file, others);
        var source = new VerilogSource(file, files);
        if (source.Block is not { } module)
        {
            return null;
        }

        var problems = ImmutableArray.CreateBuilder<CodeProblem>();
        var declared = source.ParametersOf(module);
        var settable = declared.Where(p => p is { IsLocal: false, IsNumber: true }).ToList();
        var written = new Dictionary<string, VerilogParameter>(source.PackageConstants, StringComparer.Ordinal);
        foreach (var parameter in declared)
        {
            written[parameter.Name] = parameter;
        }

        // What the part sets, and then what the source says.
        var set = new Dictionary<string, VerilogConstants.Value>(StringComparer.Ordinal);
        foreach (var parameter in settable)
        {
            if (values.FirstOrDefault(v => v.Key.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase)).Value is not { } given || string.IsNullOrWhiteSpace(given))
            {
                continue;
            }

            if (!EngineeringNotation.TryParse(given, out var value, out _) || value.IsExpression)
            {
                problems.Add(new($"{parameter.Name} has to be a number, as the module is built with it. It can't be an expression or swept.", 0));
            }
            else if (parameter.IsWhole && !double.IsInteger(value.Number))
            {
                problems.Add(new($"{parameter.Name} has to be a whole number.", 0));
            }
            else
            {
                set[parameter.Name] = new(value.Number, parameter.IsReal || !double.IsInteger(value.Number));
            }
        }

        var known = new Dictionary<string, (VerilogConstants.Value? Value, bool UsesSettable)>(StringComparer.Ordinal);
        var usesSettable = false;
        VerilogConstants constants = null!;
        constants = new VerilogConstants(Find);
        var parameters = ImmutableArray.CreateBuilder<CodeParameter>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plain = new VerilogConstants(_ => null);
        foreach (var parameter in settable)
        {
            var byDefault = plain.Of(parameter.Value);
            CheckName(parameter.Name, parameter.Line, isParameter: true);
            parameters.Add(new(parameter.Name, byDefault is { } number ? EngineeringNotation.FormatDisplay(number.Number) : null, parameter.Comment));
            if (byDefault is { } same && set.TryGetValue(parameter.Name, out var own) && same.Number == own.Number)
            {
                set.Remove(parameter.Name); // It is built as it is.
            }
        }

        var pins = ImmutableArray.CreateBuilder<CodePin>();
        foreach (var port in source.PortsOf(module))
        {
            if (port.Problem is { } problem)
            {
                problems.Add(new(problem, port.Line));
                continue;
            }

            CheckName(port.Name, port.Line, isParameter: false);
            int? width = null;
            string? range = null;
            if (port.Ranges.Length > 0 || port.TypeWidth is not null)
            {
                usesSettable = false;
                var size = port.Ranges.Aggregate((double?)(port.TypeWidth ?? 1), (product, r) => constants.Of(r.First) is { } first && constants.Of(r.Last) is { } last && double.IsInteger(first.Number) && double.IsInteger(last.Number)
                    ? product * (Math.Abs(first.Number - last.Number) + 1)
                    : null);
                var text = string.Concat(port.Ranges.Select(r => $"[{r.First}:{r.Last}]")).Replace(" ", "", StringComparison.Ordinal);
                if (size is not (>= 1 and <= MaxWidth))
                {
                    problems.Add(new(size is null
                        ? $"The width of {port.Name}, {text}, can't be worked out. Melange knows numbers, parameters, the operators and $clog2."
                        : $"{port.Name} has {size.Value.ToString("0", CultureInfo.InvariantCulture)} bits. A pin can have {MaxWidth}.", port.Line));
                    size = 1;
                }

                width = (int)size;
                range = usesSettable ? text : null;
            }

            pins.Add(new(port.Name, width, port.IsOutput) { Range = range });
        }

        if (pins.Count == 0 && problems.Count == 0)
        {
            problems.Add(new($"{module.Name} has no pins. Give the module some, such as: module {module.Name}(input clk, output q);", module.Line));
        }

        return new(file.Name, module.Name, pins.ToImmutable(), parameters.ToImmutable(), Description(), files, problems.ToImmutable())
        {
            Settings = [.. settable.Where(p => set.ContainsKey(p.Name)).Select(p => $"{p.Name}={Written(set[p.Name])}")],
            VerilogSources = sources,
            _withValues = given => ReadVerilog(file, others, given)!,
        };

        VerilogConstants.Value? Find(string name)
        {
            if (!known.TryGetValue(name, out var found))
            {
                known[name] = (null, false); // For one that is defined by itself.
                var before = usesSettable;
                usesSettable = settable.Exists(p => p.Name == name);
                VerilogConstants.Value? value = set.TryGetValue(name, out var given) ? given
                    : !written.TryGetValue(name, out var parameter) ? null
                    : constants.Of(parameter.Value) is not { } own ? null
                    : parameter.IsReal ? own with { IsReal = true } : own;
                known[name] = found = (value, usesSettable);
                usesSettable = before;
            }

            usesSettable |= found.UsesSettable;
            return found.Value;
        }

        // Attributes can be in between.
        string Description()
        {
            var above = source.Text.Split('\n')[..(module.Line - 1)].AsEnumerable().Reverse().SkipWhile(l => l.TrimStart().StartsWith("(*", StringComparison.Ordinal)).Reverse();
            var text = string.Concat(above.Select(l => l + "\n"));
            return DescriptionAbove(text, text.Length);
        }

        void CheckName(string name, int line, bool isParameter)
        {
            if (!names.Add(name))
            {
                problems.Add(new($"Two pins or parameters are called {name}. Upper and lower case count as the same.", line));
            }
            else if (name.StartsWith(ReservedPrefix, StringComparison.OrdinalIgnoreCase) || (isParameter && name.Equals(ComponentDefinition.PrefixProperty, StringComparison.OrdinalIgnoreCase)))
            {
                problems.Add(new($"The name {name} is taken by Melange.", line));
            }
        }
    }

    /// <summary>A value as Verilator takes it. A plain number has 32 bits there.</summary>
    private static string Written(VerilogConstants.Value value)
    {
        if (!value.IsReal)
        {
            return value.Number is >= int.MinValue and <= int.MaxValue ? value.Number.ToString("0", CultureInfo.InvariantCulture)
                : $"{(value.Number < 0 ? "-" : "")}64'sd{Math.Abs(value.Number).ToString("0", CultureInfo.InvariantCulture)}";
        }

        var text = value.Number.ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant();
        return text.AsSpan().IndexOfAny('.', 'e') < 0 ? text + ".0" : text;
    }

    /// <summary>A source with the files that it includes, and those with modules and packages that it uses. The second are the ones Verilator has to be given.</summary>
    private static (ImmutableArray<CodeFile> Files, ImmutableArray<string> Sources) UsedBy(CodeFile file, ImmutableArray<CodeFile> others)
    {
        var definedIn = new Dictionary<string, CodeFile>(StringComparer.Ordinal);
        foreach (var other in others.Where(f => IsVerilogName(f.Name) && !f.Name.Equals(file.Name, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var name in VerilogSource.NamesIn(other.Text))
            {
                definedIn.TryAdd(name, other);
            }
        }

        foreach (var name in VerilogSource.NamesIn(file.Text))
        {
            definedIn.Remove(name);
        }

        var files = new List<CodeFile>();
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<CodeFile>();
        Use(file);
        return ([file, .. files.Where(f => f != file)], [.. sources.Select(f => f.Name).Where(n => !included.Contains(n) || n == file.Name)]);

        // What a file uses goes before it.
        void Use(CodeFile used)
        {
            if (files.Contains(used))
            {
                return;
            }

            files.Add(used);
            foreach (var one in VerilogSource.IncludesIn(used.Text).Select(name => Included(used, name)).OfType<CodeFile>())
            {
                included.Add(one.Name);
                Use(one);
            }

            foreach (var name in VerilogSource.WordsIn(used.Text))
            {
                if (definedIn.TryGetValue(name, out var other))
                {
                    Use(other);
                }
            }

            if (IsVerilogName(used.Name))
            {
                sources.Add(used);
            }
        }

        CodeFile? Included(CodeFile from, string name) =>
            new[] { from.Name[..(from.Name.LastIndexOf('/') + 1)], "" }.Select(f => others.FirstOrDefault(o => o.Name.Equals(Normalize(f + name), StringComparison.OrdinalIgnoreCase))).FirstOrDefault(f => f is not null);
    }
}
