using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Schematic.Hierarchy;

namespace Melange.Schematic.Editing;

/// <summary>Adds a parameter to a sheet, or gives the one named <paramref name="Name"/> another name, value or comment.</summary>
/// <param name="SheetId">The sheet.</param>
/// <param name="Name">The parameter to replace; null adds one at the end.</param>
/// <param name="Parameter">What it becomes; null removes it.</param>
public sealed record SetSheetParameter(ObjectId SheetId, string? Name, SheetParameter? Parameter) : SchematicEdit
{
    public override string Label => Parameter is null ? $"Delete parameter {Name}" : Name is null ? $"Add parameter {Parameter.Name}" : $"Set {Parameter.Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (Parameter?.Problem is { } problem)
        {
            throw new EditException(problem);
        }

        return document.UpdateSheet(SheetId, sheet =>
        {
            var index = Name is null ? -1 : sheet.Parameters.FindIndex(p => Is(p, Name));
            if (Name is not null && index < 0)
            {
                throw new EditException($"Sheet {sheet.Name} has no parameter {Name}.");
            }

            if (Parameter is null)
            {
                return index < 0 ? sheet : sheet with { Parameters = sheet.Parameters.RemoveAt(index) };
            }

            var clash = sheet.Parameters.FindIndex(p => Is(p, Parameter.Name));
            if (clash >= 0 && clash != index)
            {
                throw new EditException($"Sheet {sheet.Name} already has a parameter {sheet.Parameters[clash].Name}.");
            }

            return index < 0 ? sheet with { Parameters = sheet.Parameters.Add(Parameter) }
                : sheet.Parameters[index] == Parameter ? sheet
                : sheet with { Parameters = sheet.Parameters.SetItem(index, Parameter) };
        });
    }

    public override bool TryMerge(IEdit<SchematicDocument> next, [NotNullWhen(true)] out IEdit<SchematicDocument>? merged)
    {
        merged = next is SetSheetParameter { Name: { } name, Parameter: { } parameter } set && set.SheetId == SheetId && Parameter is not null &&
                 Is(Parameter, name) && Is(parameter, name)
            ? this with { Parameter = parameter }
            : null;
        return merged is not null;
    }

    private static bool Is(SheetParameter parameter, string name) => string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Adds a model to the project's library, replaces <paramref name="Old"/>, or removes it.</summary>
/// <param name="Old">The model to replace or remove; null adds one.</param>
/// <param name="Model">What it becomes; null removes it.</param>
public sealed record SetModel(ProjectModel? Old, ProjectModel? Model) : SchematicEdit
{
    public override string Label => Model is null ? $"Delete model {Old?.Name}" : Old is null ? $"Add model {Model.Name}" : $"Change model {Model.Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var models = document.Models;
        var index = Old is null ? -1 : models.FindIndex(m => m.IsSame(Old));
        if (Old is not null && index < 0)
        {
            throw new EditException($"The project has no model {Old.Name}.");
        }

        if (Model is null)
        {
            return index < 0 ? document : document with { Models = models.RemoveAt(index) };
        }

        var clash = models.FindIndex(m => m.IsSame(Model));
        if (clash >= 0 && clash != index)
        {
            throw new EditException($"The project already has a {(Model.IsSubcircuit ? "subcircuit" : "model")} {models[clash].Name}.");
        }

        return index < 0 ? document with { Models = models.Add(Model) }
            : models[index] == Model ? document
            : document with { Models = models.SetItem(index, Model) };
    }
}

/// <summary>Copies library parts into the project, in place of the copies it has of the same parts.</summary>
public sealed record KeepParts(ImmutableArray<ProjectPart> Parts) : SchematicEdit
{
    public override string Label => Parts is [var only] ? $"Keep {only.Reference.Name} in the project" : $"Keep {Parts.Length} parts in the project";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var parts = document.Parts;
        foreach (var part in Parts)
        {
            var index = parts.FindIndex(p => p.Is(part.Reference));
            parts = index < 0 ? parts.Add(part) : parts[index] == part ? parts : parts.SetItem(index, part);
        }

        return ReferenceEquals(parts, document.Parts) ? document : document with { Parts = parts };
    }
}

/// <summary>Adds a part that was made in the project, or changes one. With another name, the sheets follow.</summary>
/// <param name="Part">The part.</param>
/// <param name="Old">What it was called before; null for a new one.</param>
public sealed record SavePart(ProjectPart Part, ComponentRef? Old = null) : SchematicEdit
{
    public override string Label => $"{(Old is null ? "Add" : "Change")} part {Part.Reference.Name}";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var index = Old is { } old ? document.Parts.FindIndex(p => p.Is(old)) : -1;
        var clash = document.Parts.FindIndex(p => p.Is(Part.Reference));
        if (clash >= 0 && clash != index)
        {
            throw new EditException($"The project already has a part {document.Parts[clash].Reference.Name}.");
        }

        var changed = index < 0 ? document with { Parts = document.Parts.Add(Part) }
            : document.Parts[index] == Part ? document
            : document with { Parts = document.Parts.SetItem(index, Part) };
        if (Old is not { } before || before == Part.Reference)
        {
            return changed;
        }

        foreach (var sheet in document.Sheets)
        {
            changed = changed.UpdateSheet(sheet.Id, s => s.With(s.Components.Where(c => string.Equals(c.Definition.ToString(), before.ToString(), StringComparison.OrdinalIgnoreCase)).Select(c => c with { Definition = Part.Reference })));
        }

        return changed;
    }
}

/// <summary>Takes the copy of a part out of the project; what uses it goes back to the part of the library.</summary>
public sealed record RemovePart(ComponentRef Reference) : SchematicEdit
{
    public override string Label => $"Remove {Reference.Name} from the project";

    public override SchematicDocument Apply(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var index = document.Parts.FindIndex(p => p.Is(Reference));
        return index >= 0 ? document with { Parts = document.Parts.RemoveAt(index) } : throw new EditException($"The project has no part {Reference}.");
    }
}

/// <summary>What <see cref="MoveDefinitions"/> moved.</summary>
public sealed record DefinitionMove(SchematicDocument Document, ImmutableArray<string> Parameters, ImmutableArray<string> Models)
{
    /// <summary>The names of the couplings between inductors.</summary>
    public ImmutableArray<string> Couplings { get; init; } = [];

    public bool IsEmpty => Parameters.IsEmpty && Models.IsEmpty && Couplings.IsEmpty;
}

/// <summary>
/// Takes the <c>.param</c>, <c>.model</c> and <c>.subckt</c> lines out of directives: parameters become those of their sheet, and
/// models go to the project's library. <c>K</c> lines become couplings of the inductors on their sheet. The circuit stays the same. What would change it stays where it is: a second
/// definition of a name, a coupling of inductors that are not all on the sheet, and a model on a sheet used as a block that uses the block's parameters or whose name means
/// something else on another sheet.
/// </summary>
/// <param name="Directives">The directives to look at; null for all.</param>
/// <param name="Replace">Whether a definition replaces the one the sheet or project already has, as when the user types a new one.</param>
public sealed partial record MoveDefinitions(ImmutableArray<ObjectId>? Directives = null, bool Replace = false) : SchematicEdit
{
    public override string Label => "Move definitions off the schematic";

    public override SchematicDocument Apply(SchematicDocument document) => Move(document).Document;

    /// <summary>Whether a directive's text has a line that this could move.</summary>
    public static bool HasDefinitions(string text) => DefinitionLine().IsMatch(text ?? "");

    public DefinitionMove Move(SchematicDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var parameters = ImmutableArray.CreateBuilder<string>();
        var models = ImmutableArray.CreateBuilder<string>();
        var couplings = ImmutableArray.CreateBuilder<string>();
        var hierarchy = SheetHierarchy.Of(document);

        // Models of the top level count everywhere already, so they come first.
        foreach (var id in document.Sheets.Select(s => s.Id).OrderBy(hierarchy.IsBlock).ToList())
        {
            var stay = hierarchy.IsBlock(id) ? OnlyForBlock(document, id) : null;
            foreach (var directive in document.GetSheet(id).Directives.Where(d => (Directives is not { } only || only.Contains(d.Id)) && HasDefinitions(d.Text)).ToList())
            {
                var text = TakeModels(ref document, stay, directive.Text, models);
                text = TakeParameters(ref document, id, text, parameters);
                text = TakeCouplings(ref document, id, text, couplings);
                if (text != directive.Text)
                {
                    document = document.UpdateSheet(id, s => string.IsNullOrWhiteSpace(text) ? s.Without([directive.Id]) : s.With(directive with { Text = text }));
                }
            }
        }

        return new DefinitionMove(document, parameters.ToImmutable(), models.ToImmutable()) { Couplings = couplings.ToImmutable() };
    }

    /// <param name="document">The document, which gets the models.</param>
    /// <param name="stay">The models that have to stay on a sheet used as a block; null for a sheet of the top level.</param>
    /// <param name="text">The directive.</param>
    /// <param name="moved">Gets the names of the models.</param>
    private string TakeModels(ref SchematicDocument document, List<ProjectModel>? stay, string text, ImmutableArray<string>.Builder moved)
    {
        var found = ProjectModel.Read(text, out var rest);
        var kept = new List<string>();
        foreach (var model in found)
        {
            // Twice at the top level is an error the simulator should still report.
            var index = document.Models.FindIndex(m => m.IsSame(model));
            var isFree = index < 0 || Replace || (stay is not null && SameText(document.Models[index], model));
            if (!isFree || stay?.Exists(m => m.IsSame(model)) == true)
            {
                kept.Add(model.Text);
                continue;
            }

            document = document with { Models = index < 0 ? document.Models.Add(model) : Replace ? document.Models.SetItem(index, model) : document.Models };
            moved.Add(model.Name);
        }

        return kept.Count == found.Count ? text : string.Join('\n', kept.Append(rest).Where(t => t.Length > 0));
    }

    private static bool SameText(ProjectModel known, ProjectModel model) =>
        string.Equals(Spaces().Replace(known.Text, " "), Spaces().Replace(model.Text, " "), StringComparison.OrdinalIgnoreCase);

    /// <summary>The models of a sheet used as a block that mean something only there, with those that refer to them.</summary>
    private static List<ProjectModel> OnlyForBlock(SchematicDocument document, ObjectId sheet)
    {
        var on = document.GetSheet(sheet);
        var models = on.Directives.SelectMany(d => ProjectModel.Read(d.Text, out _)).ToList();
        var own = BlockParameters.Of(on).Select(p => p.Name).Concat(BlockParameters.Computed(on))
            .Concat(on.Directives.SelectMany(d => Function().Matches(d.Text)).Select(m => m.Groups["name"].Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stay = models.Where(m => References(m).Overlaps(own) || models.Exists(o => !ReferenceEquals(o, m) && o.IsSame(m)) || !MeansTheSameElsewhere(document, sheet, m)).ToList();
        while (models.Where(m => !stay.Contains(m) && stay.Exists(s => References(m).Contains(s.Name))).ToList() is { Count: > 0 } more)
        {
            stay.AddRange(more);
        }

        return stay;
    }

    /// <summary>Whether no other sheet has another idea of the model's name.</summary>
    private static bool MeansTheSameElsewhere(SchematicDocument document, ObjectId sheet, ProjectModel model)
    {
        if (document.Models.Find(m => m.IsSame(model)) is { } known)
        {
            return SameText(known, model);
        }

        // Without a definition of its own, a sheet that uses the name means the simulator's model. Parts have the type's name as their default.
        return document.Sheets.Where(s => s.Id != sheet).All(s =>
            s.Directives.SelectMany(d => ProjectModel.Read(d.Text, out _)).FirstOrDefault(m => m.IsSame(model)) is { } own
                ? SameText(own, model)
                : !model.Name.Equals(model.Type, StringComparison.OrdinalIgnoreCase) &&
                  !s.Components.SelectMany(c => c.Properties.Values).Concat(s.Directives.Select(d => d.Text)).Any(t => Words(t).Contains(model.Name)));
    }

    /// <summary>The names a model may refer to: all in its text but its own and those of what it sets.</summary>
    private static HashSet<string> References(ProjectModel model)
    {
        var words = Words(Assigned().Replace(model.Text, " "));
        words.ExceptWith([model.Name, model.Type]);
        return words;
    }

    private string TakeParameters(ref SchematicDocument document, ObjectId sheet, string text, ImmutableArray<string>.Builder moved)
    {
        // The .param lines inside a subcircuit are the subcircuit's.
        if (Subcircuit().IsMatch(text))
        {
            return text;
        }

        var kept = new List<string>();
        var changed = false;
        foreach (var line in BlockParameters.LogicalLines(text))
        {
            if (Parameters(line) is not { } found)
            {
                kept.Add(line);
                continue;
            }

            var left = new List<SheetParameter>();
            foreach (var parameter in found)
            {
                var on = document.GetSheet(sheet);
                var index = on.Parameters.FindIndex(p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0 && !Replace)
                {
                    left.Add(parameter);
                    continue;
                }

                document = document.ReplaceSheet(on with { Parameters = index < 0 ? on.Parameters.Add(parameter) : on.Parameters.SetItem(index, parameter with { Comment = parameter.Comment ?? on.Parameters[index].Comment }) });
                moved.Add(parameter.Name);
            }

            changed |= left.Count < found.Count;
            if (left.Count == found.Count)
            {
                kept.Add(line);
            }
            else
            {
                kept.AddRange(left.Select(p => p.ToSpice() + (p.Comment is null ? "" : $" ; {p.Comment}")));
            }
        }

        return changed ? string.Join('\n', kept).Trim('\n') : text;
    }

    private string TakeCouplings(ref SchematicDocument document, ObjectId sheet, string text, ImmutableArray<string>.Builder moved)
    {
        if (Subcircuit().IsMatch(text))
        {
            return text;
        }

        var kept = new List<string>();
        var lines = BlockParameters.LogicalLines(text);
        foreach (var line in lines)
        {
            var on = document.GetSheet(sheet);
            if (Coupling(on, line) is not { } coupling)
            {
                kept.Add(line);
                continue;
            }

            if (Replace && on.Couplings.Find(c => string.Equals(c.Name, coupling.Name, StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                coupling = coupling with { Id = known.Id };
            }

            // Another sheet's K1 is in the way only where both simulate together, and the netlist sees to that.
            if (SetCoupling.Problem(on, coupling) is not null)
            {
                kept.Add(line);
                continue;
            }

            document = new SetCoupling(sheet, coupling.Id, coupling).Apply(document);
            moved.Add(coupling.Name);
        }

        return kept.Count == lines.Count ? text : string.Join('\n', kept).Trim('\n');
    }

    /// <summary>The coupling a <c>K</c> line describes; null when it is another line, or names what is not one inductor of the sheet.</summary>
    private static InductorCoupling? Coupling(Sheet sheet, string line)
    {
        if (CouplingLine().Match(string.Join(' ', line.Split('\n').Select((part, i) => part.Split(';')[0].TrimStart() is var code && i > 0 ? code.TrimStart('+') : code))) is not { Success: true } match)
        {
            return null;
        }

        var inductors = ImmutableArray.CreateBuilder<ObjectId>();
        foreach (Capture name in match.Groups["inductor"].Captures)
        {
            if (sheet.Components.Where(c => string.Equals(c.Designator, name.Value, StringComparison.OrdinalIgnoreCase)).Take(2).ToList() is not [var only])
            {
                return null;
            }

            inductors.Add(only.Id);
        }

        // As for parameters: only a number that reads differently in Melange's notation is written anew.
        return new InductorCoupling(ObjectId.NewId(), match.Groups["name"].Value, inductors.ToImmutable(), SheetParameter.FromSpice("k", match.Groups["k"].Value).Value);
    }

    /// <summary>The parameters of a <c>.param</c> line; null when it is another line or not understood, such as a function.</summary>
    private static List<SheetParameter>? Parameters(string line)
    {
        // Each part of a continued line can have a comment.
        var comments = new List<string>();
        var code = string.Join(' ', line.Split('\n').Select((part, i) =>
        {
            var semicolon = part.IndexOf(';', StringComparison.Ordinal);
            if (semicolon >= 0)
            {
                comments.Add(part[(semicolon + 1)..].Trim());
                part = part[..semicolon];
            }

            return i == 0 ? part : part.TrimStart().TrimStart('+');
        }));
        if (Param().Match(code) is not { Success: true } match)
        {
            return null;
        }

        var list = match.Groups["list"].Value;
        var found = BlockParameters.Assignments(list).Select(a => SheetParameter.FromSpice(a.Name, a.Value)).ToList();
        if (found.Count == 0 || !list.TrimStart().StartsWith(found[0].Name, StringComparison.Ordinal) || found.Exists(p => p.Problem is not null || FunctionBody().IsMatch(p.Value)) ||
            found.DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Count() < found.Count)
        {
            return null;
        }

        var comment = string.Join(' ', comments.Where(c => c.Length > 0));
        return comment.Length == 0 ? found : [found[0] with { Comment = comment }, .. found.Skip(1)];
    }

    private static HashSet<string> Words(string text) => Word().Matches(text).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>A name that starts with L is an inductor in SPICE.</summary>
    [GeneratedRegex(@"^\s*(?<name>K\w*)(\s+(?<inductor>L[^\s{}=]*)){2,}\s+(?<k>\{[^{}]*\}|[^\s{}=]+)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CouplingLine();

    [GeneratedRegex(@"^[ \t]*(\.(params?|model|subckt)\b|K\w*[ \t]+L)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex DefinitionLine();

    [GeneratedRegex(@"^[ \t]*\.(subckt|ends)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Subcircuit();

    [GeneratedRegex(@"^\s*\.params?\s+(?<list>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Param();

    /// <summary>A function definition; <c>.param f(x)=...</c> is one too.</summary>
    [GeneratedRegex(@"\.(func|params?)\s+(?<name>[A-Za-z_]\w*)\s*\([^()]*\)\s*=?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Function();

    /// <summary>The rest of a function definition that follows a parameter on its line, as in <c>1 f(x)=2*x</c>.</summary>
    [GeneratedRegex(@"\)\s*=(?!=)")]
    private static partial Regex FunctionBody();

    /// <summary>The names of what a text sets, as in <c>IS=1f</c>.</summary>
    [GeneratedRegex(@"[A-Za-z_]\w*\s*=(?!=)")]
    private static partial Regex Assigned();

    /// <summary>Names as models have them: <c>2N3904</c>, <c>BC547B</c>, <c>1N4148-A</c>.</summary>
    [GeneratedRegex(@"[A-Za-z0-9_]+(?:[-./][A-Za-z0-9_]+)*", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
