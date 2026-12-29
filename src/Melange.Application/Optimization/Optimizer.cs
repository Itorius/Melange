using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Schematic;
using Melange.Simulation;

namespace Melange.Application.Optimization;

/// <summary>
/// Finds part and parameter values that make a circuit reach its goals (docs/architecture/13-optimizer.md): it simulates sets of
/// values with the profile's analysis and lets <see cref="ParameterSearch"/> decide which. Its runs are not
/// the user's, so they are kept out of the run history and deleted when they are read.
/// </summary>
internal sealed class Optimizer(SimulationService simulation)
{
    /// <summary>The folder in <c>.melange</c> its runs are in while they go on.</summary>
    private const string RunKind = "optimizer";

    /// <summary>More sets than this in one run make the netlist and results large without saving much time.</summary>
    private const int SetsPerRun = 32;

    public async Task<OptimizationResult> RunAsync(
        SchematicDocument schematic,
        SimulationProfile profile,
        string? projectFolder,
        ISimulatorBackend backend,
        SimulatorInstallation installation,
        SimulationRunOptions? options,
        Action<OptimizationProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        var settings = profile.Optimization ?? new OptimizationSettings();
        var diagnostics = new DiagnosticCollector();
        diagnostics.AddRange(settings.Validate(profile));
        var circuit = diagnostics.HasErrors ? null : TunedCircuit.Create(schematic, profile, settings, simulation.Catalog, diagnostics);
        if (circuit is null)
        {
            return Failed(diagnostics.ToList());
        }

        Trial? start = null, best = null;
        var simulations = 0;
        var search = new ParameterSearch([.. circuit.Values.Select(v => v.Range)], settings.Goals, settings.MaxSimulations, SimulateAsync, (count, trial) =>
        {
            start ??= trial;
            best = trial;
            simulations = count;
            onProgress?.Invoke(new OptimizationProgress(count, GoalsOf(trial).Count(g => g.IsMet), settings.Goals.Length));
        });

        try
        {
            (start, best) = await search.RunAsync().ConfigureAwait(false);
            simulations = search.Simulations;
            return Result(best.IsMet ? OptimizationStatus.Reached : OptimizationStatus.Closest);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return start is null ? new OptimizationResult(OptimizationStatus.Cancelled, [], [], 0, null, []) : Result(OptimizationStatus.Cancelled);
        }
        catch (SimulationFailedException e)
        {
            return Failed(e.Diagnostics);
        }

        OptimizationResult Result(OptimizationStatus status) => new(
            status,
            [.. circuit.Values.Select((v, i) => new OptimizedValue(v.Name, v.Unit, start!.Values[i], best!.Values[i]))],
            GoalsOf(best!),
            simulations,
            best!.Values.SequenceEqual(start!.Values) ? null : circuit.EditFor(best.Values),
            []);

        IReadOnlyList<OptimizedGoal> GoalsOf(Trial trial) =>
        [
            .. settings.Goals.Select((g, i) => new OptimizedGoal(g, start!.Results[i], trial.Results[i], GoalError.IsMet(g, trial.Results[i], start.Results[i]))),
        ];

        async Task<IReadOnlyList<GoalValue[]>> SimulateAsync(IReadOnlyList<double[]> sets)
        {
            var results = new List<GoalValue[]>(sets.Count);
            foreach (var batch in sets.Chunk(SetsPerRun))
            {
                results.AddRange(await SimulateBatchAsync(batch).ConfigureAwait(false));
            }

            return results;
        }

        async Task<IReadOnlyList<GoalValue[]>> SimulateBatchAsync(double[][] sets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (tried, repeated) = circuit.With(sets);
            var limits = (options ?? new SimulationRunOptions()) with { LiveResults = false, Extent = null, SnapshotHash = null };
            var result = await simulation.RunAsync(tried, repeated, $"{profile.Name} - optimizer", projectFolder, RunKind, backend, installation, limits, null, cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (result is { Outcome.Succeeded: true, Dataset: { } dataset })
                {
                    return GoalReader.Read(dataset, settings.Goals, result.Netlist.Artifact.SourceMap, sets.Length);
                }

                if (start is null)
                {
                    IReadOnlyList<Diagnostic> errors = [.. result.Diagnostics.Where(d => d.IsError)];
                    throw new SimulationFailedException(errors.Count > 0 ? errors : [Problem($"The circuit could not be simulated with its present values: {result.Outcome.Message ?? "there are no results"}")]);
                }
            }
            catch (FormatException e)
            {
                throw new SimulationFailedException([Problem(e.Message)]);
            }
            finally
            {
                result.Dataset?.Dispose();
                Delete(result.Folder);
            }

            // One set the simulator gives up on ends the whole run, so find it; the others still count.
            if (sets.Length == 1)
            {
                return [new GoalValue[settings.Goals.Length]];
            }

            var half = sets.Length / 2;
            return [.. await SimulateBatchAsync(sets[..half]).ConfigureAwait(false), .. await SimulateBatchAsync(sets[half..]).ConfigureAwait(false)];
        }
    }

    private static OptimizationResult Failed(IReadOnlyList<Diagnostic> diagnostics) => new(OptimizationStatus.Failed, [], [], 0, null, diagnostics);

    private static Diagnostic Problem(string message) => Diagnostic.Error(AnalysisCodes.Optimization, message);

    private static void Delete(RunFolder? folder)
    {
        try
        {
            if (folder is not null)
            {
                Directory.Delete(folder.Path, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A virus scanner may still look at it; it only takes some space.
        }
    }

    private sealed class SimulationFailedException(IReadOnlyList<Diagnostic> diagnostics) : Exception
    {
        public IReadOnlyList<Diagnostic> Diagnostics { get; } = diagnostics;
    }
}
