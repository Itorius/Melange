using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Melange.Library.CodeBlocks;

namespace Melange.Simulation.CodeBlocks;

/// <summary>
/// Builds the code blocks that are written in Verilog: Verilator turns the module into C++, and the C++ compiler makes a library of that, the library of
/// Verilator and what connects them to ngspice (docs/architecture/05-simulators.md, "Verilator").
/// </summary>
public sealed partial class VerilogCompiler(CppCompiler compiler, Verilator verilator)
{
    private const string Runtime = "melange_runtime.cpp";
    private const string RuntimeObject = "melange_runtime.o";

    /// <summary>The library is without its own way to end the program, which would be ngspice.</summary>
    private static readonly string[] Defines = ["-DVL_TIME_CONTEXT", "-DVL_USER_FINISH", "-DVL_USER_STOP", "-DVL_USER_FATAL"];

    // Blocks that are built at the same time need the same library.
    private readonly SemaphoreSlim _runtime = new(1, 1);

    /// <summary>What is said where there is no Verilator.</summary>
    public const string MissingVerilator = "Blocks in Verilog need Verilator, and this computer has none. Get it in Settings under Simulators.";

    /// <summary>The library of a code block, made now when there is none yet.</summary>
    /// <param name="block">The block, with the values of its parameters.</param>
    /// <param name="onCompile">Told when it really has to compile, which takes some seconds the first time.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task<CompilerBuild> CompileAsync(CodeBlock block, Func<ValueTask>? onCompile = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (await verilator.DetectAsync(cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return CompilerBuild.Failed(MissingVerilator);
        }

        if (found.Problem is { } unusable)
        {
            return CompilerBuild.Failed($"Verilator at {found.Executable} can't be used: {unusable}");
        }

        var include = Path.Combine(verilator.RootOf(found)!, "include");
        var arguments = Verilator.Arguments(block.VerilogSources, block.Type, CodeBlock.ModelClass, block.Settings);
        var version = $"{found.Version} {File.GetLastWriteTimeUtc(found.Executable).Ticks}";
        return await compiler.BuildLibraryAsync(
            new(block.File, block.FilesToCompile(), $"{version} {string.Join(' ', arguments)}", [.. Defines, .. compiler.LibraryArguments(CodeBlock.EntryName, RuntimeObject)], PrepareAsync), onCompile, cancellationToken).ConfigureAwait(false);

        async Task<IReadOnlyList<CompilerError>> PrepareAsync(string work)
        {
            if (await verilator.TranslateAsync(found, arguments, work, cancellationToken).ConfigureAwait(false) is { Count: > 0 } errors)
            {
                return errors;
            }

            var header = await File.ReadAllTextAsync(Path.Combine(work, CodeBlock.ModelClass + ".h"), cancellationToken).ConfigureAwait(false);
            var generated = Directory.GetFiles(work, CodeBlock.ModelClass + "*.cpp").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal);
            var (model, mistakes) = Connect(block, header, generated);
            if (mistakes.Count > 0)
            {
                return mistakes;
            }

            await File.WriteAllTextAsync(Path.Combine(work, CodeBlock.ModelName), model, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            CopyLibrary(include, work, "*.h");
            var runtime = await RuntimeAsync(include, version, cancellationToken).ConfigureAwait(false);
            if (runtime.Path is not { } path)
            {
                return runtime.Errors;
            }

            File.Copy(path, Path.Combine(work, RuntimeObject), overwrite: true);
            return [];
        }
    }

    /// <summary>The library that everything of Verilator needs. It takes longer than a module, and is the same for all.</summary>
    private async Task<CompilerBuild> RuntimeAsync(string include, string version, CancellationToken cancellationToken)
    {
        await _runtime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string[] parts = ["verilated.cpp", "verilated_threads.cpp", "verilated_save.cpp"];
            return await compiler.BuildObjectAsync(
                new("The library of Verilator", [new(Runtime, string.Concat(parts.Select(p => $"#include \"{p}\"\n")))], version, [.. Defines, .. compiler.ObjectArguments(Runtime)], work =>
                {
                    CopyLibrary(include, work, "*.h");
                    CopyLibrary(include, work, "*.cpp");
                    return Task.FromResult<IReadOnlyList<CompilerError>>([]);
                }), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _runtime.Release();
        }
    }

    /// <summary>Puts the library beside what needs it, as MinGW cannot read every letter that its own folder can have.</summary>
    private static void CopyLibrary(string include, string work, string pattern)
    {
        foreach (var file in Directory.GetFiles(include, "verilated" + pattern))
        {
            File.Copy(file, Path.Combine(work, Path.GetFileName(file)), overwrite: true);
        }
    }

    /// <summary>
    /// The header that includes what Verilator wrote, and says what it calls each pin. Verilator has read the source better than Melange, so a pin that is
    /// another one there is a mistake.
    /// </summary>
    internal static (string Header, IReadOnlyList<CompilerError> Errors) Connect(CodeBlock block, string header, IEnumerable<string> generated)
    {
        var ports = Port().Matches(header).ToDictionary(m => m.Groups["name"].Value, m => Math.Abs(Number(m, "first") - Number(m, "last")) + 1);
        var text = new StringBuilder("#pragma once\n");
        var errors = new List<CompilerError>();
        foreach (var file in generated)
        {
            text.Append(CultureInfo.InvariantCulture, $"#include \"{file}\"\n");
        }

        foreach (var (i, pin) in block.Pins.Index())
        {
            // Two underscores are how it separates names of its own, and what is a word of C++ gets something in front.
            var name = pin.Name.Replace("__", "___05F", StringComparison.Ordinal);
            name = ports.ContainsKey(name) ? name : "__SYM__" + name;
            if (!ports.TryGetValue(name, out var width))
            {
                errors.Add(new(block.File, 0, $"The pin {pin.Name} is not in what Verilator made of {block.Type}."));
            }
            else if (width != (pin.Width ?? 1))
            {
                errors.Add(new(block.File, 0, $"The pin {pin.Name} has {width.ToString(CultureInfo.InvariantCulture)} bits, and Melange read {(pin.Width ?? 1).ToString(CultureInfo.InvariantCulture)}. Write its width with numbers or parameters only."));
            }

            text.Append(CultureInfo.InvariantCulture, $"#define {CodeBlock.PinMacro}{i} {name}\n");
        }

        return (text.ToString(), errors);

        static int Number(Match match, string group) => int.Parse(match.Groups[group].ValueSpan, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"\bVL_(?:IN|OUT)(?:8|16|64|W)?\(\(?&?(?<name>\w+)\)?,(?<first>\d{1,6}),(?<last>\d{1,6})", RegexOptions.CultureInvariant)]
    private static partial Regex Port();
}
