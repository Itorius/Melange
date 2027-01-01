using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Melange.Core.Units;
using Melange.Formats.LTspice.Models;
using Melange.Library;
using Melange.Library.Symbols;
using Melange.Library.VerilogA;
using Melange.Schematic;

namespace Melange.Application.Models;

public enum PartLanguage
{
    Spice,
    VerilogA,
}

/// <summary>What the user says about a parameter of a subcircuit, as SPICE has no place for it.</summary>
public sealed record ParameterNote(Unit? Unit, string Description);

/// <summary>Something about the text of a part.</summary>
/// <param name="Message">What it is, in sentences.</param>
/// <param name="IsError">Whether the text cannot be a part because of it.</param>
/// <param name="File">The file of a Verilog-A model it is in; null when that is not known, or for SPICE text.</param>
/// <param name="Line">The line it is about, from 1; 0 for none.</param>
public sealed record PartProblem(string Message, bool IsError, string? File = null, int Line = 0);

/// <summary>What a <see cref="PartDraft"/> makes.</summary>
/// <param name="Part">The part; null when something is wrong.</param>
/// <param name="Problems">What is wrong, and what to know about it.</param>
public sealed record PartBuild(PartContent? Part, ImmutableArray<PartProblem> Problems)
{
    /// <summary>The subcircuits, models or modules in the text that can be the part.</summary>
    public ImmutableArray<string> Members { get; init; } = [];

    /// <summary>The one that is the part; null for none.</summary>
    public string? Member { get; init; }

    /// <summary>The shape that was drawn; null for a symbol that was kept as it is.</summary>
    public PartShape? Shape { get; init; }

    /// <summary>The nodes of the model, in its order.</summary>
    public ImmutableArray<string> Nodes { get; init; } = [];

    /// <summary>The pins as they are placed; in the order of the model for a symbol that was kept.</summary>
    public ImmutableArray<PlacedPin> Pins { get; init; } = [];

    /// <summary>Whether the user says what the parameters are; otherwise the source or Melange does.</summary>
    public bool TakesNotes { get; init; }

    /// <summary>What the part says about itself when the user does not.</summary>
    public string Kind { get; init; } = "";
}

/// <summary>
/// A part as the part editor has it (docs/architecture/03-schematic-model.md, "Parts made in Melange"): the text of its model, and how it is drawn.
/// The text says which pins and parameters there are; <see cref="Build"/> makes the part.
/// </summary>
public sealed partial record PartDraft(PartLanguage Language, ImmutableArray<VerilogAFile> Files)
{
    /// <summary>The source of parts that were made in Melange. They are in the project, and not in a library.</summary>
    public const string SourceId = "project";

    /// <summary>What the part is; empty for what its text or its symbol says.</summary>
    public string Description { get; init; } = "";

    /// <summary>The subcircuit, model or module that is the part, for a text with several; null for the first.</summary>
    public string? Member { get; init; }

    /// <summary>The shape; null for the one that fits the pins.</summary>
    public PartShape? Shape { get; init; }

    /// <summary>How the pins are placed in <see cref="Shape"/>.</summary>
    public ImmutableArray<PlacedPin> Pins { get; init; } = [];

    /// <summary>A symbol that was not drawn by Melange, to be kept as it is; null for others.</summary>
    public SymbolDefinition? Symbol { get; init; }

    public ImmutableDictionary<string, ParameterNote> Notes { get; init; } = ImmutableDictionary<string, ParameterNote>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    /// <summary>A part written in SPICE.</summary>
    public static PartDraft Spice(string text) => new(PartLanguage.Spice, [new VerilogAFile("", text)]);

    /// <summary>A part written in Verilog-A, in a file that is called like its module.</summary>
    public static PartDraft VerilogA(string text) => new(PartLanguage.VerilogA, [new VerilogAFile("", text)]);

    /// <summary>The shapes that a part with this many pins can have.</summary>
    public static IEnumerable<PartShape> ShapesFor(int pins) => PartSymbols.For(pins);

    /// <summary>What the places for pins in a shape are for, in the order of <see cref="PartBuild.Pins"/>; empty for a box.</summary>
    public static ImmutableArray<string> PlacesOf(PartShape shape) => PartSymbols.Places(shape);

    /// <summary>Whether a part has all its text, so that it can be edited: a file that only a simulator can read has not.</summary>
    public static bool CanEdit(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return PartFile.CanWrite(definition) && (definition.ModelText is not null || definition.VerilogA is not null);
    }

    /// <summary>The draft that gives an existing part, for which <see cref="CanEdit"/> holds.</summary>
    public static PartDraft Of(ComponentDefinition definition, SymbolDefinition? symbol)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var draft = definition.VerilogA?.Current() is { } verilog ? new PartDraft(PartLanguage.VerilogA, verilog.Files) { Member = verilog.Module }
            : definition.ModelText is { } text ? Spice(text())
            : throw new ArgumentException($"{definition.Reference} has no text.", nameof(definition));
        var reference = new ComponentRef(definition.Source, definition.Name);
        if (draft.Language == PartLanguage.Spice)
        {
            var words = definition.Template.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            draft = draft with { Member = draft.Build(reference).Members.LastOrDefault(m => words.Any(w => w == ModelPart.Literal(m) || w.StartsWith(ModelPart.Literal(m) + "{", StringComparison.Ordinal))) };
        }

        var plain = draft.Build(reference);
        draft = draft with
        {
            Description = definition.Description == plain.Kind ? "" : definition.Description,
            Notes = plain.TakesNotes ? draft.Notes.AddRange(definition.Parameters.Where(p => p.Unit is not null || p.Description.Length > 0).Select(p => KeyValuePair.Create(p.Name, new ParameterNote(p.Unit, p.Description)))) : draft.Notes,
        };
        if (plain.Part?.Symbol is not { } drawn || symbol is null)
        {
            return draft;
        }

        var drawing = new PartDrawing(symbol.Pins, symbol.Graphics);
        return drawing.Equals(new PartDrawing(drawn.Pins, drawn.Graphics)) ? draft
            : PartSymbols.Read(drawing, plain.Nodes, TitleOf(reference, plain.Member!)) is { } read ? draft with { Shape = read.Shape, Pins = read.Pins }
            : draft with { Symbol = symbol };
    }

    /// <summary>Makes the part. It never throws for a text that is not right.</summary>
    /// <param name="reference">What schematics call it.</param>
    /// <param name="others">The subcircuits and modules that the project has apart from this part, see <see cref="ProjectParts.ModelNames"/>.</param>
    public PartBuild Build(ComponentRef reference, IReadOnlyDictionary<string, string>? others = null) =>
        Files.Sum(f => (long)f.Text.Length) > 0 && Files.Any(f => !string.IsNullOrWhiteSpace(f.Text))
            ? Language == PartLanguage.Spice ? BuildSpice(reference, others) : BuildVerilogA(reference, others)
            : Failed(Language == PartLanguage.Spice ? "Write a .subckt with its .ends, or a .model of a diode or transistor." : "Write a module, which is the part.");

    private PartBuild BuildSpice(ComponentRef reference, IReadOnlyDictionary<string, string>? others)
    {
        var text = Files[0].Text.ReplaceLineEndings("\n");
        var library = ModelLibraryReader.Read(text, "");
        if (library.IsEncrypted)
        {
            return Failed("This text is encrypted, and only LTspice can read it.");
        }

        // A subcircuit that another one uses is a building block, and so is a model beside a subcircuit.
        var used = library.Subcircuits.SelectMany(s => s.Uses.Where(u => !Same(u, s.Name))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tops = library.Subcircuits.Where(s => !used.Contains(s.Name)).ToList();
        var models = library.Subcircuits.Count > 0 ? [] : library.Models.Where(m => ModelPart.Of(m, "x", () => "") is not null).ToList();
        ImmutableArray<string> members = [.. library.Subcircuits.Count > 0 ? (tops.Count > 0 ? tops : library.Subcircuits).Select(s => s.Name) : models.Select(m => m.Name)];
        if (members.IsEmpty)
        {
            return Failed(library.Models.Count > 0
                ? $"A .model of type {library.Models[0].Type} is not a part by itself, only those of diodes and transistors are. Put it in a .subckt with the part that uses it."
                : "Write a .subckt with its .ends, or a .model of a diode or transistor.");
        }

        var member = members.FirstOrDefault(m => Same(m, Member)) ?? members[0];
        var failed = new PartBuild(null, []) { Members = members, Member = member };
        var subcircuit = library.Subcircuits.FirstOrDefault(s => Same(s.Name, member));
        if (subcircuit?.Unsupported is { } reason)
        {
            return failed with { Problems = [new($"{member} can't be simulated: {reason}.", true, Line: LineOf(text, $".subckt {member}"))] };
        }

        // Anything beside the definitions would be a part of every circuit that has this one.
        _ = ProjectModel.Read(text, out var rest);
        if (Statements().Matches(rest).Select(m => m.Value.Trim()).FirstOrDefault(s => !Shared().IsMatch(s)) is { } stray)
        {
            return failed with { Problems = [new($"This is outside of the .subckt: {stray}", true, Line: LineOf(text, stray))] };
        }

        if (subcircuit is not null && (subcircuit.Nodes.Count == 0 || subcircuit.Nodes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != subcircuit.Nodes.Count))
        {
            return failed with { Problems = [new(subcircuit.Nodes.Count == 0 ? $"{member} has no pins. They go after its name: .subckt {member} IN OUT" : $"{member} has two pins with one name.", true, Line: LineOf(text, $".subckt {member}"))] };
        }

        // A single definition stays as it was written, with its comments. Of several, the others go inside the subcircuit.
        var extract = new ModelExtract([library]);
        var saved = library.Subcircuits.Count + library.Shared.Count == 1 ? text.Trim('\n', ' ', '\t')
            : subcircuit is not null ? extract.Subcircuit(subcircuit) : extract.Model(member);
        var problems = ImmutableArray.CreateBuilder<PartProblem>();
        foreach (var include in library.Includes)
        {
            problems.Add(new($"It loads {include}, which will not be in the project. Paste what it needs from that file instead.", false, Line: LineOf(text, include)));
        }

        var inside = ModelLibraryReader.Read(saved, "").Defined;
        var left = library.Subcircuits.Select(s => s.Name).Where(n => !inside.Contains(n)).Concat(library.Shared.Where(s => !saved.Contains(s.Text, StringComparison.Ordinal)).SelectMany(s => s.Names)).ToList();
        if (left.Count > 0)
        {
            problems.Add(new($"{member} does not use {string.Join(", ", left)}, so the part is saved without {(left.Count == 1 ? "it" : "them")}.", false));
        }

        if (subcircuit is not null && library.Includes.Count == 0)
        {
            foreach (var missing in library.Subcircuits.Where(s => inside.Contains(s.Name)).SelectMany(s => s.Uses).Distinct(StringComparer.OrdinalIgnoreCase).Where(u => !library.Defined.Contains(u) && others?.ContainsKey(u) != true))
            {
                problems.Add(new($"It uses the subcircuit {missing}, which neither this text nor the project has.", false, Line: LineOf(text, missing)));
            }
        }

        if (subcircuit?.Nodes.FirstOrDefault(n => n == "0" || Same(n, "GND")) is { } ground)
        {
            problems.Add(new($"ngspice takes {ground} for the ground of the circuit, whatever this pin is connected to. Another name, such as COM, avoids that.", false, Line: LineOf(text, $".subckt {member}")));
        }

        if (subcircuit is not null && others?.TryGetValue(member, out var owner) == true)
        {
            problems.Add(new($"There is a {member} in {owner} too. One circuit can't have both, so give this .subckt another name.", false, Line: LineOf(text, $".subckt {member}")));
        }

        var part = subcircuit is not null ? ModelPart.Of(subcircuit, reference.Name, () => saved) : ModelPart.Of(models.First(m => m.Name == member), reference.Name, () => saved)!;
        return Finish(reference, part, [.. subcircuit?.Nodes ?? part.Definition.Pins.Select(p => p.Name)], failed with { Problems = problems.ToImmutable(), TakesNotes = subcircuit is not null });
    }

    private PartBuild BuildVerilogA(ComponentRef reference, IReadOnlyDictionary<string, string>? others)
    {
        // A new file is called like its module, which is not known yet.
        var isUnnamed = Files[0].Name.Length == 0;
        VerilogASource source;
        try
        {
            source = VerilogASource.Read(isUnnamed ? [new VerilogAFile("model.va", Files[0].Text)] : Files);
        }
        catch (InvalidDataException e)
        {
            return Failed($"This can't be used: {e.Message}.");
        }

        if (source.Modules.IsEmpty)
        {
            return Failed("Write a module, which is the part.");
        }

        var module = source.Modules.FirstOrDefault(m => m.Name == Member) ?? source.Modules.FirstOrDefault(m => m.Problem is null) ?? source.Modules[0];
        var build = new PartBuild(null, []) { Members = [.. source.Modules.Select(m => m.Name)], Member = module.Name };
        var line = LineOf(Files[0].Text, $"module {module.Name}");
        if (module.Problem is { } problem)
        {
            return build with { Problems = [new($"{module.Name} can't be a part: it {problem}.", true, null, line)] };
        }

        var problems = ImmutableArray.CreateBuilder<PartProblem>();
        foreach (var missing in source.Missing)
        {
            problems.Add(new($"It includes {missing}, which the part does not have. It will not compile without.", false, null, LineOf(Files[0].Text, missing)));
        }

        if (ModelPart.LeftOut(module) is { Count: > 0 } names)
        {
            problems.Add(new($"Melange can't set {string.Join(", ", names)}, which {(names.Count == 1 ? "keeps its" : "keep their")} default.", false));
        }

        if (others?.TryGetValue(module.Name, out var owner) == true)
        {
            problems.Add(new($"There is a {module.Name} in {owner} too. One circuit can't have both, so give this module another name.", false, null, line));
        }

        var name = VerilogAModel.IsFileName(module.Name + ".va") ? module.Name + ".va" : "model.va";
        var model = VerilogAModel.FromSource(module.Name, isUnnamed ? [new VerilogAFile(name, Files[0].Text)] : Files);
        return Finish(reference, ModelPart.Of(module, reference.Name, model), module.Ports, build with { Problems = problems.ToImmutable() });
    }

    private PartBuild Finish(ComponentRef reference, ModelPart part, ImmutableArray<string> nodes, PartBuild build)
    {
        var made = part.Definition;
        build = build with { Nodes = nodes, Kind = part.Kind };
        var title = TitleOf(reference, build.Member!);

        // A part that was imported has the name of its model on it, and one made here its own.
        var auto = PartSymbols.Read(new PartDrawing(part.Symbol.Pins, part.Symbol.Graphics), nodes, build.Member!)
            ?? throw new InvalidOperationException($"The symbol of {build.Member} was not drawn by PartSymbols.");
        PartShape? shape;
        ImmutableArray<PlacedPin> pins;
        PartDrawing drawing;
        if (Symbol is { } kept && kept.Pins.Length == nodes.Length)
        {
            (shape, pins) = (null, [.. nodes.Select((n, i) => new PlacedPin(n, kept.Pins[i].Name))]);
            drawing = new PartDrawing(kept.Pins, kept.Graphics);
        }
        else
        {
            (shape, pins) = Shape is { } wanted ? (PartSymbols.For(nodes.Length).Contains(wanted) ? wanted : PartShape.Box, Placed(nodes, auto.Pins)) : auto;
            if (pins.Select(p => p.Name.Trim()).Any(n => n.Length == 0) || pins.DistinctBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase).Count() != pins.Length)
            {
                return build with { Problems = [.. build.Problems, new("Every pin needs a name of its own.", true)], Shape = shape, Pins = pins };
            }

            drawing = PartSymbols.Draw(shape.Value, [.. pins.Select(p => p with { Name = p.Name.Trim() })], nodes, title);
        }

        var description = Description.Trim() is { Length: > 0 } text ? text : part.Kind;
        var definition = new ComponentDefinition(
            reference.Source, reference.Name, made.SpicePrefix,
            [.. drawing.Pins.Select(p => new PinDefinition(p.Name, p.Position))],
            [.. made.Parameters.Select(p => build.TakesNotes && Notes.TryGetValue(p.Name, out var note) ? p with { Unit = note.Unit, Description = note.Description.Trim() } : p)],
            made.Template.Text)
        {
            Description = description,
            ModelParameter = made.ModelParameter,
            ModelText = made.ModelText,
            VerilogA = made.VerilogA,
        };
        var symbol = new SymbolDefinition(reference.Source, reference.Name, drawing.Pins, drawing.Graphics) { Description = description };
        return build with { Part = new PartContent(reference.ToString(), definition, symbol), Shape = shape, Pins = pins };
    }

    /// <summary>The pins as they were placed, for the nodes that the text has now.</summary>
    private ImmutableArray<PlacedPin> Placed(ImmutableArray<string> nodes, ImmutableArray<PlacedPin> auto)
    {
        var placed = Pins.ToList();
        var gone = placed.Where(p => !nodes.Contains(p.Node)).ToList();
        var added = nodes.Where(n => !placed.Exists(p => p.Node == n)).ToList();
        if (gone.Count == 1 && added.Count == 1)
        {
            // One that got another name stays where it is, and keeps the name it was given.
            var at = placed.IndexOf(gone[0]);
            placed[at] = gone[0] with { Node = added[0], Name = gone[0].Name == gone[0].Node ? added[0] : gone[0].Name };
            return [.. placed];
        }

        placed.RemoveAll(gone.Contains);
        return [.. placed, .. added.Select(n => auto.First(p => p.Node == n))];
    }

    private static string TitleOf(ComponentRef reference, string member) => Same(reference.Source, SourceId) ? reference.Name : member;

    /// <summary>The line that starts with these words, or else has the text; 0 for none.</summary>
    private static int LineOf(string text, string what)
    {
        var words = what.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var at = Array.FindIndex(lines, l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(words.Length).SequenceEqual(words, StringComparer.OrdinalIgnoreCase));
        return (at >= 0 ? at : Array.FindIndex(lines, l => l.Contains(what, StringComparison.OrdinalIgnoreCase))) + 1;
    }

    private static PartBuild Failed(string message) => new(null, [new PartProblem(message, true)]);

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // Lines that are no comments and do not go on the one before.
    [GeneratedRegex(@"^[ \t]*[^\s*;+].*$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Statements();

    [GeneratedRegex(@"^\.(params?|func|lib|inc|include)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Shared();
}
