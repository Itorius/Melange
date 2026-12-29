using System.Collections.Immutable;
using Melange.Core.Diagnostics;

namespace Melange.Analysis;

/// <summary>
/// A named, saved simulation setup: one primary analysis plus options, saved vectors, sweeps and measurements.
/// A project can hold several ("Startup transient", "Loop gain AC").
/// </summary>
public sealed record SimulationProfile(string Name, SimulationAnalysis Analysis)
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Simulator options (<c>.options</c>) by name, kept sorted so files stay stable. Names are
    /// case-insensitive and stored in lower case, whatever dictionary is assigned.
    /// </summary>
    public ImmutableSortedDictionary<string, string> Options
    {
        get;
        init => field = Normalize(value);
    } = NoOptions;

    /// <summary>Vectors to save, for example <c>V(out)</c> or <c>I(R1)</c>; empty saves everything.</summary>
    public ImmutableArray<string> Saves
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    /// <summary>Most nested sweeps a profile can have (LTspice's limit for <c>.step</c>).</summary>
    public const int MaxSweeps = 3;

    /// <summary>
    /// Sweeps (<c>.step</c>) that repeat the analysis, outermost first; empty runs it once.
    /// </summary>
    public ImmutableArray<ParameterSweep> Sweeps
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    /// <summary>
    /// Measurements (<c>.meas</c>) taken from the results of the profile's analysis. Signal names may use the
    /// schematic's net and part names.
    /// </summary>
    public ImmutableArray<Measurement> Measurements
    {
        get;
        init => field = value.IsDefault ? [] : value;
    } = [];

    /// <summary>Repeats the analysis with part values moved within their tolerances; null runs the nominal values only.</summary>
    public ToleranceSettings? Tolerance { get; init; }

    /// <summary>What the optimizer changes and has to reach; null when it was not set up. Ordinary runs do not use it.</summary>
    public OptimizationSettings? Optimization { get; init; }

    /// <summary>
    /// Let the simulator compress waveforms lossily. Off by default, so results are exact
    /// (for LTspice this writes <c>.options plotwinsize=0</c>).
    /// </summary>
    public bool CompressWaveforms { get; init; }

    public IReadOnlyList<Diagnostic> Validate()
    {
        var diagnostics = new DiagnosticCollector();

        if (string.IsNullOrWhiteSpace(Name))
        {
            diagnostics.Error(AnalysisCodes.ProfileName, "A simulation profile needs a name.");
        }

        if (Analysis is null)
        {
            diagnostics.Error(AnalysisCodes.ProfileAnalysis, $"Profile '{Name}' has no analysis.");
        }
        else
        {
            Analysis.Validate(diagnostics);
        }

        foreach (var (name, value) in Options)
        {
            if (!IsOptionName(name))
            {
                diagnostics.Error(AnalysisCodes.ProfileOption, $"'{name}' is not a valid option name.");
            }
            else if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace))
            {
                diagnostics.Error(AnalysisCodes.ProfileOption, $"Option '{name}' needs a value without spaces or line breaks.");
            }
            else if (name == "plotwinsize")
            {
                diagnostics.Warning(AnalysisCodes.ProfileOption, "Use the waveform compression setting instead of the plotwinsize option; the setting wins.");
            }
        }

        foreach (var save in Saves)
        {
            if (string.IsNullOrWhiteSpace(save) || save.Any(char.IsWhiteSpace))
            {
                diagnostics.Error(AnalysisCodes.ProfileSave, $"'{save}' is not a vector name; it must not be empty or contain spaces or line breaks.");
            }
        }

        if (Sweeps.Length > MaxSweeps)
        {
            diagnostics.Error(AnalysisCodes.ProfileSweeps, $"Profile '{Name}' has {Sweeps.Length} sweeps; at most {MaxSweeps} can be nested.");
        }

        foreach (var sweep in Sweeps)
        {
            sweep.Validate(diagnostics, Name);
        }

        foreach (var duplicate in Sweeps.GroupBy(s => (s.Kind, s.Target.ToUpperInvariant())).Where(g => g.Count() > 1))
        {
            diagnostics.Error(AnalysisCodes.SweepTarget, $"{duplicate.First().Target} is swept more than once in profile '{Name}'.");
        }

        if (Tolerance is not null)
        {
            Tolerance.Validate(diagnostics);
            if (!Sweeps.IsEmpty)
            {
                diagnostics.Error(AnalysisCodes.Tolerance, $"Profile '{Name}' has both sweeps and tolerance runs; use two profiles, one for each.");
            }
        }

        foreach (var measurement in Measurements)
        {
            measurement.Validate(diagnostics, Analysis);
        }

        foreach (var duplicate in Measurements.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && !string.IsNullOrWhiteSpace(g.Key)))
        {
            diagnostics.Error(AnalysisCodes.MeasurementName, $"Two measurements are named '{duplicate.Key}' in profile '{Name}'.");
        }

        return diagnostics.ToList();
    }

    /// <summary>Sets an option; names are case-insensitive and stored in lower case.</summary>
    public SimulationProfile WithOption(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        return this with { Options = Options.SetItem(name.ToLowerInvariant(), value) };
    }

    private static ImmutableSortedDictionary<string, string> Normalize(ImmutableSortedDictionary<string, string>? options)
    {
        if (options is null || options.Count == 0)
        {
            return NoOptions;
        }

        if (options.KeyComparer == StringComparer.Ordinal && options.Keys.All(k => k == k.ToLowerInvariant()))
        {
            return options;
        }

        // Later duplicates (by case) win, as SetItem would.
        var builder = NoOptions.ToBuilder();
        foreach (var (name, value) in options)
        {
            builder[name.ToLowerInvariant()] = value;
        }

        return builder.ToImmutable();
    }

    public bool Equals(SimulationProfile? other) =>
        other is not null &&
        Name == other.Name &&
        Equals(Analysis, other.Analysis) &&
        Equals(Tolerance, other.Tolerance) &&
        Equals(Optimization, other.Optimization) &&
        CompressWaveforms == other.CompressWaveforms &&
        Saves.SequenceEqual(other.Saves) &&
        Sweeps.SequenceEqual(other.Sweeps) &&
        Measurements.SequenceEqual(other.Measurements) &&
        Options.Count == other.Options.Count &&
        Options.All(o => other.Options.TryGetValue(o.Key, out var v) && v == o.Value);

    public override int GetHashCode() => HashCode.Combine(Name, Analysis, CompressWaveforms, Saves.Length, Options.Count, Sweeps.Length, Measurements.Length, Tolerance);

    private static bool IsOptionName(string name) => ParameterSweep.IsIdentifier(name);
}
