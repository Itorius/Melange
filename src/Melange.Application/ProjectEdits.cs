using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Melange.Analysis;
using Melange.Core;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.Application;

/// <summary>
/// The part of a project that edits change and undo restores: the schematic and the simulation profiles.
/// Saving, sheet file names and preferences are not undo steps, so they live outside it.
/// </summary>
public sealed record ProjectState(SchematicDocument Schematic, ImmutableList<SimulationProfile> Profiles)
{
    /// <summary>
    /// The renames of nets and parts made so far. They tell the session which names to change in what lives outside the undo steps, such
    /// as plots, when a step is made or undone.
    /// </summary>
    internal ImmutableList<ChangedNames> Renames { get; init; } = [];

    public bool Equals(ProjectState? other) =>
        other is not null &&
        Renames.SequenceEqual(other.Renames) &&
        (ReferenceEquals(Schematic, other.Schematic) || Schematic.Equals(other.Schematic)) &&
        (ReferenceEquals(Profiles, other.Profiles) || Profiles.SequenceEqual(other.Profiles));

    public override int GetHashCode() => HashCode.Combine(Schematic, Profiles.Count);

    public SimulationProfile? FindProfile(string name) =>
        Profiles.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    internal int IndexOfProfile(string name) =>
        Profiles.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>An undoable change to a <see cref="ProjectState"/>.</summary>
public abstract record ProjectEdit : IEdit<ProjectState>
{
    public abstract string Label { get; }

    public abstract ProjectState Apply(ProjectState state);

    public virtual bool TryMerge(IEdit<ProjectState> next, [NotNullWhen(true)] out IEdit<ProjectState>? merged)
    {
        merged = null;
        return false;
    }

    private protected static void RequireValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new EditException("A simulation profile needs a name.");
        }
    }

    private protected static int RequireProfile(ProjectState state, string name)
    {
        var index = state.IndexOfProfile(name);
        return index >= 0 ? index : throw new EditException($"There is no profile named '{name}'.");
    }
}

/// <summary>A schematic edit, as one step of the project's undo history.</summary>
public sealed record SchematicChange(SchematicEdit Edit) : ProjectEdit
{
    public override string Label => Edit.Label;

    public override ProjectState Apply(ProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var schematic = Edit.Apply(state.Schematic);
        return ReferenceEquals(schematic, state.Schematic) ? state : state with { Schematic = schematic };
    }

    public override bool TryMerge(IEdit<ProjectState> next, [NotNullWhen(true)] out IEdit<ProjectState>? merged)
    {
        if (next is SchematicChange other && Edit.TryMerge(other.Edit, out var edit) && edit is SchematicEdit schematicEdit)
        {
            merged = new SchematicChange(schematicEdit);
            return true;
        }

        merged = null;
        return false;
    }
}

/// <summary>An edit with another undo label, such as one that says that an agent made it.</summary>
public sealed record LabelledEdit(string Label, ProjectEdit Edit) : ProjectEdit
{
    public override string Label { get; } = Label;

    public override ProjectState Apply(ProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return Edit.Apply(state);
    }
}

/// <summary>Adds a profile; its name must be new (names ignore case).</summary>
public sealed record AddProfile(SimulationProfile Profile) : ProjectEdit
{
    public override string Label => $"Add profile {Profile.Name}";

    public override ProjectState Apply(ProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        RequireValidName(Profile.Name);
        if (state.FindProfile(Profile.Name) is not null)
        {
            throw new EditException($"There is already a profile named '{Profile.Name}'.");
        }

        return state with { Profiles = state.Profiles.Add(Profile) };
    }
}

/// <summary>
/// Replaces the profile named <paramref name="Name"/> with <paramref name="Profile"/>, which may have a new name.
/// Consecutive changes to the same profile merge, so typing into a field is one undo step.
/// </summary>
public sealed record UpdateProfile(string Name, SimulationProfile Profile) : ProjectEdit
{
    public override string Label => string.Equals(Name, Profile.Name, StringComparison.Ordinal)
        ? $"Change profile {Name}"
        : $"Rename profile {Name} to {Profile.Name}";

    public override ProjectState Apply(ProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        RequireValidName(Profile.Name);
        var index = RequireProfile(state, Name);
        var clash = state.IndexOfProfile(Profile.Name);
        if (clash >= 0 && clash != index)
        {
            throw new EditException($"There is already a profile named '{Profile.Name}'.");
        }

        return Equals(state.Profiles[index], Profile) ? state : state with { Profiles = state.Profiles.SetItem(index, Profile) };
    }

    public override bool TryMerge(IEdit<ProjectState> next, [NotNullWhen(true)] out IEdit<ProjectState>? merged)
    {
        // Merge only edits that keep the name, so a rename stays its own step.
        if (next is UpdateProfile other && string.Equals(other.Name, Profile.Name, StringComparison.Ordinal) && string.Equals(other.Name, other.Profile.Name, StringComparison.Ordinal) && string.Equals(Name, Profile.Name, StringComparison.Ordinal))
        {
            merged = this with { Profile = other.Profile };
            return true;
        }

        merged = null;
        return false;
    }
}

/// <summary>Removes a profile.</summary>
public sealed record RemoveProfile(string Name) : ProjectEdit
{
    public override string Label => $"Delete profile {Name}";

    public override ProjectState Apply(ProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state with { Profiles = state.Profiles.RemoveAt(RequireProfile(state, Name)) };
    }
}

/// <summary>Copies a profile under a new name, placed after the original.</summary>
public sealed record DuplicateProfile(string Name, string NewName) : ProjectEdit
{
    public override string Label => $"Duplicate profile {Name}";

    public override ProjectState Apply(ProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        RequireValidName(NewName);
        var index = RequireProfile(state, Name);
        if (state.FindProfile(NewName) is not null)
        {
            throw new EditException($"There is already a profile named '{NewName}'.");
        }

        return state with { Profiles = state.Profiles.Insert(index + 1, state.Profiles[index] with { Name = NewName }) };
    }

    /// <summary>"<paramref name="name"/> copy", or "… copy 2" and so on when that is taken.</summary>
    public static string FreeName(ProjectState state, string name)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(name);
        var candidate = $"{name} copy";
        for (var n = 2; state.FindProfile(candidate) is not null; n++)
        {
            candidate = $"{name} copy {n}";
        }

        return candidate;
    }
}

/// <summary>
/// Turns the analysis directives (<c>.op</c>, <c>.dc</c>, <c>.ac</c>, <c>.tran</c>) of a directive on the sheet into
/// the analysis of a profile, in one undo step: the lines leave the directive (the directive goes when nothing
/// is left), and the profile is changed, or added when there is none by that name. A directive with two analyses
/// cannot be converted, nor one whose analysis uses a form a profile cannot hold.
/// </summary>
public sealed record DirectiveToProfile(ObjectId DirectiveId, string ProfileName) : ProjectEdit
{
    public override string Label => $"Move analysis to profile {ProfileName}";

    public override ProjectState Apply(ProjectState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        RequireValidName(ProfileName);
        var sheet = state.Schematic.FindSheetOf(DirectiveId) ?? throw new EditException("The directive is no longer on the sheet.");
        var directive = sheet.Find(DirectiveId) as Directive ?? throw new EditException("That object is not a directive.");

        var lines = directive.Text.ReplaceLineEndings("\n").Split('\n');
        var analysisLines = lines.Where(AnalysisDirective.IsAnalysisCard).ToList();
        if (analysisLines.Count == 0)
        {
            throw new EditException("The directive has no .op, .dc, .ac or .tran line.");
        }

        if (analysisLines.Count > 1)
        {
            throw new EditException("The directive has more than one analysis; a profile holds one.");
        }

        var analysis = AnalysisDirective.Parse(analysisLines[0], out var sweeps, out var reason) ?? throw new EditException(reason ?? "The analysis cannot be read.");

        var rest = string.Join('\n', lines.Where(l => !AnalysisDirective.IsAnalysisCard(l))).Trim('\n');
        var schematic = state.Schematic.UpdateSheet(sheet.Id, s => string.IsNullOrWhiteSpace(rest)
            ? s.Without([DirectiveId])
            : s.With(directive with { Text = rest }));

        var index = state.IndexOfProfile(ProfileName);
        var profiles = index >= 0
            ? state.Profiles.SetItem(index, state.Profiles[index] with
            {
                Analysis = analysis,
                Sweeps = [.. sweeps, .. state.Profiles[index].Sweeps.Where(s => !sweeps.Any(n => n.Kind == s.Kind && n.Target.Equals(s.Target, StringComparison.OrdinalIgnoreCase)))],
            })
            : state.Profiles.Add(new SimulationProfile(ProfileName, analysis) { Sweeps = sweeps });
        return state with { Schematic = schematic, Profiles = profiles };
    }

    /// <summary>Whether the directive holds exactly one analysis that a profile can hold.</summary>
    public static bool CanConvert(Directive directive)
    {
        ArgumentNullException.ThrowIfNull(directive);
        var analyses = directive.Text.ReplaceLineEndings("\n").Split('\n').Where(AnalysisDirective.IsAnalysisCard).ToList();
        return analyses.Count == 1 && AnalysisDirective.Parse(analyses[0], out _, out _) is not null;
    }

    /// <summary>A profile name for the analysis: "Transient", "AC", "DC sweep" or "Operating point".</summary>
    public static string DefaultName(SimulationAnalysis analysis) => AnalysisDirective.DefaultProfileName(analysis);
}
