using System.Collections.Immutable;
using Melange.Core.Diagnostics;

namespace Melange.Analysis;

/// <summary>
/// A named, saved simulation setup: one primary analysis plus options and saved vectors.
/// A project can hold several ("Startup transient", "Loop gain AC").
/// </summary>
public sealed record SimulationProfile(string Name, SimulationAnalysis Analysis)
{
    /// <summary>Simulator options (<c>.options</c>) by name, kept sorted so files stay stable.</summary>
    public ImmutableSortedDictionary<string, string> Options { get; init; } =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Vectors to save, for example <c>V(out)</c> or <c>I(R1)</c>; empty saves everything.</summary>
    public ImmutableArray<string> Saves { get; init; } = [];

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
            diagnostics.Error(AnalysisCodes.ProfileName, $"Profile '{Name}' has no analysis.");
        }
        else
        {
            Analysis.Validate(diagnostics);
        }

        foreach (var (name, _) in Options)
        {
            if (!IsOptionName(name))
            {
                diagnostics.Error(AnalysisCodes.ProfileOption, $"'{name}' is not a valid option name.");
            }
        }

        foreach (var save in Saves)
        {
            if (string.IsNullOrWhiteSpace(save))
            {
                diagnostics.Error(AnalysisCodes.ProfileSave, "A saved vector cannot be empty.");
            }
        }

        return diagnostics.ToList();
    }

    /// <summary>Sets an option; names are case-insensitive and stored in lower case.</summary>
    public SimulationProfile WithOption(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        return this with { Options = Options.Remove(name).Add(name.ToLowerInvariant(), value) };
    }

    public bool Equals(SimulationProfile? other) =>
        other is not null &&
        Name == other.Name &&
        Equals(Analysis, other.Analysis) &&
        CompressWaveforms == other.CompressWaveforms &&
        Saves.SequenceEqual(other.Saves) &&
        Options.Count == other.Options.Count &&
        Options.All(o => other.Options.TryGetValue(o.Key, out var v) && v == o.Value);

    public override int GetHashCode() => HashCode.Combine(Name, Analysis, CompressWaveforms, Saves.Length, Options.Count);

    private static bool IsOptionName(string name) =>
        name.Length > 0 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
