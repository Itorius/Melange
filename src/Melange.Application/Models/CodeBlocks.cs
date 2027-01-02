using System.Collections.Concurrent;
using Melange.Core.Diagnostics;
using Melange.Library.CodeBlocks;
using Melange.Netlist;
using Melange.Simulation;
using Melange.Simulation.CodeBlocks;

namespace Melange.Application.Models;

/// <summary>The built code blocks of a run, or why it can't have them.</summary>
/// <param name="Built">Each block with its library.</param>
/// <param name="Problems">What is wrong; then nothing may run.</param>
/// <param name="IsCancelled">The user did not want to go on.</param>
public sealed record PreparedCode(IReadOnlyList<(CodeBlockUse Use, string Path)> Built, IReadOnlyList<Diagnostic> Problems, bool IsCancelled = false);

/// <summary>
/// Gets the code blocks of a circuit ready for a run: asks the user about a project that was not made here, and compiles what has changed
/// (docs/architecture/05-simulators.md, "Code blocks"). Nothing is compiled or run before the user has agreed.
/// </summary>
public sealed class CodeBlocks(CppCompiler compiler, ModelTrust trust, Verilator? verilator = null, Ghdl? ghdl = null)
{
    public const string NotAllowedCode = "code-block.not-allowed";
    public const string NotBuiltCode = "code-block.not-built";
    public const string NoCompilerCode = "code-block.no-compiler";
    public const string NoVerilatorCode = "code-block.no-verilator";
    public const string UnusableCode = "code-block.unusable";

    private const int AtOnce = 4;

    // Runs at the same time ask about the same project.
    private readonly SemaphoreSlim _asking = new(1, 1);

    /// <summary>For this user, with what is found in the usual places.</summary>
    public static CodeBlocks ForUser(Func<string?>? compilerPath, ModelTrust? trust = null, Func<string?>? verilatorPath = null, Func<string?>? ghdlPath = null) => new(
        new CppCompiler(HostEnvironment.Current, compilerPath, Path.Combine(Settings.AppFolders.State(), "compiled-code")),
        trust ?? new ModelTrust(ModelTrust.DefaultPath()),
        new Verilator(HostEnvironment.Current, verilatorPath),
        new Ghdl(HostEnvironment.Current, ghdlPath));

    public CppCompiler Compiler => compiler;

    /// <summary>What turns Verilog into C++ for the compiler.</summary>
    public Verilator Verilator { get; } = verilator ??= new Verilator(HostEnvironment.Current);

    /// <summary>What turns VHDL into Verilog for <see cref="Verilator"/>.</summary>
    public Ghdl Ghdl { get; } = ghdl ?? new Ghdl(HostEnvironment.Current);

    private readonly VerilogCompiler _verilog = new(compiler, verilator);

    /// <summary>The library of a code block, made now when there is none yet. The user must have agreed to its code.</summary>
    public Task<CompilerBuild> CompileAsync(CodeBlock block, Func<ValueTask>? onCompile = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        return block.IsVerilog ? _verilog.CompileAsync(block, onCompile, cancellationToken) : compiler.CompileAsync(block, onCompile, cancellationToken);
    }

    /// <summary>Whether the code of a project runs without a question.</summary>
    public bool IsTrusted(string projectFolder) => trust.Contains(ModelTrust.KeyOfFolder(projectFolder));

    /// <summary>Has the code of a project run without a question, as the user made it or said yes.</summary>
    public void Trust(string projectFolder) => trust.Add([ModelTrust.KeyOfFolder(projectFolder)]);

    /// <summary>Whether the code of a project may run, asking the user when they have not agreed to it yet.</summary>
    public async Task<bool> AgreedAsync(string projectFolder, IReadOnlyList<string> files, Func<IReadOnlyList<string>, CancellationToken, ValueTask<bool>>? agree, CancellationToken cancellationToken = default)
    {
        if (IsTrusted(projectFolder))
        {
            return true;
        }

        if (agree is null)
        {
            return false;
        }

        await _asking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsTrusted(projectFolder))
            {
                if (!await agree(files, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                Trust(projectFolder);
            }

            return true;
        }
        finally
        {
            _asking.Release();
        }
    }

    public async Task<PreparedCode> PrepareAsync(
        IReadOnlyCollection<CodeBlockUse> uses,
        string projectFolder,
        SimulationRunOptions options,
        Func<SimulationEvent, ValueTask>? onEvent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uses);
        ArgumentNullException.ThrowIfNull(options);
        var sources = uses.GroupBy(u => NameOf(u.Block), StringComparer.Ordinal).ToList();
        if (!await AgreedAsync(projectFolder, [.. sources.SelectMany(s => s.First().Block.Files).Select(f => f.Name).Distinct()], options.AgreeToCode, cancellationToken).ConfigureAwait(false))
        {
            var message = options.AgreeToCode is null
                ? "This project has code blocks, which are programs. Run it in Melange once and agree to them there."
                : "The code of this project was not allowed, so nothing was simulated.";
            return new PreparedCode([], [Diagnostic.Error(NotAllowedCode, message).For([.. uses.Select(u => u.Part)])], options.AgreeToCode is not null);
        }

        // Whether there is one is asked first, as the answer is the same for every block.
        if (await compiler.DetectAsync(cancellationToken).ConfigureAwait(false) is null)
        {
            return new PreparedCode([], [Diagnostic.Error(NoCompilerCode, CppCompiler.MissingCompiler).For([.. uses.Select(u => u.Part)])]);
        }

        if (uses.Any(u => u.Block.IsVerilog) && await Verilator.DetectAsync(cancellationToken).ConfigureAwait(false) is null)
        {
            return new PreparedCode([], [Diagnostic.Error(NoVerilatorCode, VerilogCompiler.MissingVerilator).For([.. uses.Where(u => u.Block.IsVerilog).Select(u => u.Part)])]);
        }

        var builds = new ConcurrentDictionary<string, CompilerBuild>(StringComparer.Ordinal);
        using var events = new SemaphoreSlim(1, 1);
        await Parallel.ForEachAsync(sources, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken }, async (source, stop) =>
            builds[source.Key] = await CompileAsync(source.First().Block, () => TellAsync(source.Key, stop), stop).ConfigureAwait(false)).ConfigureAwait(false);

        var problems = sources.SelectMany(s => builds[s.Key].Errors.Select(e => Diagnostic.Error(NotBuiltCode, e.ToString()).For([.. s.Select(u => u.Part)]))).ToList();
        return new PreparedCode(problems.Count > 0 ? [] : [.. uses.Select(u => (u, builds[NameOf(u.Block)].Path!))], problems);

        // A module with other values is built again.
        static string NameOf(CodeBlock block) => block.Settings.IsEmpty ? block.File : $"{block.File} ({string.Join(", ", block.Settings)})";

        async ValueTask TellAsync(string file, CancellationToken stop)
        {
            if (onEvent is null)
            {
                return;
            }

            await events.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                await onEvent(new SimulationEvent.Progress(null, $"Compiling {file}")).ConfigureAwait(false);
                await onEvent(new SimulationEvent.LogLine($"Compiling {file}", LogLevel.Info)).ConfigureAwait(false);
            }
            finally
            {
                events.Release();
            }
        }
    }
}
