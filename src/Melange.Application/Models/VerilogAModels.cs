using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Library.VerilogA;
using Melange.Netlist;
using Melange.Simulation;
using Melange.Simulation.VerilogA;

namespace Melange.Application.Models;

/// <summary>The compiled models of a run, or why it can't have them.</summary>
/// <param name="Paths">The files to load.</param>
/// <param name="Problems">What is wrong; then nothing may run.</param>
/// <param name="IsCancelled">The user did not want to go on.</param>
public sealed record PreparedModels(IReadOnlyList<string> Paths, IReadOnlyList<Diagnostic> Problems, bool IsCancelled = false);

/// <summary>
/// Gets the Verilog-A models of a circuit ready for a run: asks the user about those that came with a project, and compiles what has to be
/// (docs/architecture/05-simulators.md, "Verilog-A models"). Nothing of a model is compiled or loaded before the user has agreed.
/// </summary>
public sealed class VerilogAModels(OpenVafCompiler compiler, ModelTrust trust)
{
    public const string NotAllowedCode = "verilog-a.not-allowed";
    public const string NotCompiledCode = "verilog-a.not-compiled";
    public const string UnusableCode = "verilog-a.unusable";

    // Runs at the same time ask about the same models.
    private readonly SemaphoreSlim _asking = new(1, 1);

    /// <summary>For this user, with what is found in the usual places.</summary>
    public static VerilogAModels ForUser(Func<string?>? openVafPath) => new(
        new OpenVafCompiler(HostEnvironment.Current, Path.Combine(Settings.AppFolders.State(), "compiled-models"), openVafPath),
        new ModelTrust(ModelTrust.DefaultPath()));

    public OpenVafCompiler Compiler => compiler;

    public ModelTrust Trust => trust;

    public async Task<PreparedModels> PrepareAsync(
        IReadOnlyList<VerilogAUse> uses,
        SimulationRunOptions options,
        Func<SimulationEvent, ValueTask>? onEvent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uses);
        ArgumentNullException.ThrowIfNull(options);
        var models = uses.Select(u => (Use: u, Model: u.Model.Current())).GroupBy(u => u.Model.Hash).ToList();
        if (!await AgreedAsync([.. models.Select(m => m.First().Model)], options, cancellationToken).ConfigureAwait(false))
        {
            var message = options.AgreeToModels is null
                ? "This project brings Verilog-A models along, which run as native code. Run it in Melange once and agree to them there."
                : "The Verilog-A models of this project were not allowed, so nothing was simulated.";
            return new PreparedModels([], [Problem(NotAllowedCode, message, [.. models.SelectMany(m => m).Select(u => u.Use.Part)])], options.AgreeToModels is not null);
        }

        var problems = new List<Diagnostic>();
        var ready = new List<(string Path, OsdiFile File)>();
        foreach (var model in models)
        {
            var parts = model.Select(u => u.Use.Part).ToList();
            if (await FileOfAsync(model.First().Model, parts, problems, onEvent, cancellationToken).ConfigureAwait(false) is not { } path)
            {
                continue;
            }

            OsdiFile file;
            try
            {
                file = OsdiFile.Read(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                problems.Add(Problem(UnusableCode, $"The compiled model {Path.GetFileName(path)} can't be used: {e.Message}", parts));
                continue;
            }

            if (!file.IsForThisComputer)
            {
                problems.Add(Problem(UnusableCode, $"The compiled model {Path.GetFileName(path)} is for {file.Platform}, not for this computer. Use its source (.va) instead.", parts));
                continue;
            }

            // What is in a file of macOS is not known here; ngspice says what is wrong there.
            foreach (var (use, current) in model.Where(_ => file.Os != HostOs.MacOS))
            {
                if (file.Modules.FirstOrDefault(m => m.Name.Equals(current.CompiledPath is null ? current.NetlistName : current.Module, StringComparison.Ordinal)) is not { } module)
                {
                    problems.Add(Problem(UnusableCode, $"The model of {use.Designator} no longer has a module {current.Module}.", [use.Part]));
                }
                else if (module.Ports.Length != use.Pins)
                {
                    problems.Add(Problem(UnusableCode, $"The module {current.Module} now has {module.Ports.Length} pins, and {use.Designator} has {use.Pins}. Import its file again.", [use.Part]));
                }
            }

            ready.Add((path, file));
        }

        // ngspice takes the first module with a name, which could be that of another file.
        foreach (var use in uses.DistinctBy(u => u.Model.NetlistName, StringComparer.OrdinalIgnoreCase).Where(u => ready.Count(r => r.File.Modules.Any(m => m.Name.Equals(u.Model.NetlistName, StringComparison.OrdinalIgnoreCase))) > 1))
        {
            problems.Add(Problem(UnusableCode, $"The circuit has two Verilog-A files with a module {use.Model.Module}. ngspice cannot have both in one circuit.", [use.Part]));
        }

        return new PreparedModels([.. ready.Select(r => r.Path)], problems);
    }

    /// <summary>Whether all models may run, asking the user about those of a project that they have not agreed to yet.</summary>
    private async Task<bool> AgreedAsync(IReadOnlyList<VerilogAModel> models, SimulationRunOptions options, CancellationToken cancellationToken)
    {
        // The user's own files: a project that keeps a copy of one needs no question.
        trust.Add(models.Where(m => !m.IsFromProject).Select(m => m.Hash));
        if (models.All(m => trust.Contains(m.Hash)))
        {
            return true;
        }

        if (options.AgreeToModels is not { } agree)
        {
            return false;
        }

        await _asking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var open = models.Where(m => !trust.Contains(m.Hash)).ToList();
            if (open.Count == 0)
            {
                return true;
            }

            if (!await agree(open, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            trust.Add(open.Select(m => m.Hash));
            return true;
        }
        finally
        {
            _asking.Release();
        }
    }

    private async Task<string?> FileOfAsync(VerilogAModel model, IReadOnlyList<ObjectId> parts, List<Diagnostic> problems, Func<SimulationEvent, ValueTask>? onEvent, CancellationToken cancellationToken)
    {
        if (model.CompiledPath is { } path)
        {
            return path;
        }

        var file = model.Files[0].Name;
        var build = await compiler.CompileAsync(model, async () =>
        {
            if (onEvent is not null)
            {
                await onEvent(new SimulationEvent.Progress(null, $"Compiling {file}")).ConfigureAwait(false);
                await onEvent(new SimulationEvent.LogLine($"Compiling {file} with OpenVAF", LogLevel.Info)).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
        problems.AddRange(build.Errors.Select(e => Problem(NotCompiledCode, e.ToString(), parts)));
        return build.Path;
    }

    private static Diagnostic Problem(string code, string message, IReadOnlyList<ObjectId> parts) =>
        Diagnostic.Error(code, message).For(parts);
}
