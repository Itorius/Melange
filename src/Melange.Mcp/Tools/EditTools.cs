using System.Collections.Immutable;
using System.ComponentModel;
using Melange.Application;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Schematic.Spatial;
using ModelContextProtocol.Server;

namespace Melange.Mcp.Tools;

/// <summary>Changing the schematic. Every call is one undo step.</summary>
internal sealed class EditTools(ToolContext context)
{
    private const int Step = SheetGeometry.SnapStep;

    /// <summary>Room between a part that is placed without a position and what is there.</summary>
    private const int Gap = 8 * Step;

    private const int MaxCoordinate = 1_000_000;

    /// <summary>
    /// The directives an agent may place. The others can make the simulator read or write files anywhere (.include, .wave,
    /// .save) or belong to a profile (.tran, .step, .meas, .options).
    /// </summary>
    private static readonly string[] AllowedDirectives = [".param", ".model", ".func", ".ic", ".nodeset", ".global", ".temp"];

    /// <summary>What an agent may write inside a model; the rest could read or write files, or run commands.</summary>
    private static readonly string[] ModelCards = [".model", ".subckt", ".ends", ".param", ".params", ".func"];

    [McpServerTool(Name = "place_component", Title = "Place component", Destructive = false, OpenWorld = false)]
    [Description("""
        Places a part. The answer has where its pins are and the net each is on.
        A two-pin part placed at x, y with R0 has its first pin there and its second 64 below; R90 turns it so that the second is 64 to the left, R270 to the right.
        Leave about 100 units between parts so that wires and values fit.
        """)]
    public Task<string> PlaceComponent(
        [Description("The part's reference from search_library, such as melange-basic:resistor; or sheet:<sheet id> for a sheet as a block.")] string part,
        [Description("The position, in grid units (a grid step is 16; other values are rounded). Without x and y the part goes to the right of what is there.")] int? x = null,
        [Description("The position downwards; larger is lower on the sheet.")] int? y = null,
        [Description("R0, R90, R180 or R270 (turned clockwise), or mirrored: M0, M90, M180, M270.")] string orientation = "R0",
        [Description("The name, such as R1; the next free one when left out.")] string? designator = null,
        [Description("Parameter values by name, such as {\"value\": \"4k7\"}. In values M and Meg are mega and m is milli.")] Dictionary<string, string>? properties = null,
        [Description("The sheet's name or id; not needed when the project has one sheet.")] string? sheet = null) => context.EditAsync(view =>
    {
        var on = view.Sheet(sheet);
        if (!ComponentRef.TryParse(part, out var reference) || view.Catalog.Find(reference.ToString()) is not { } definition)
        {
            throw new ToolException($"There is no part '{part}'. search_library finds parts and gives their references.");
        }

        if (!Orientation.TryParse(orientation, out var turned))
        {
            throw new ToolException($"'{orientation}' is not an orientation. Use R0, R90, R180, R270, M0, M90, M180 or M270.");
        }

        if (x is null != y is null)
        {
            throw new ToolException("Give both x and y, or neither.");
        }

        var name = designator is null
            ? Designators.Next(definition.Kind == ComponentKind.Ground ? "GND" : definition.SpicePrefix.Length > 0 ? definition.SpicePrefix : "X", view.Document)
            : ToolContext.OneLine(designator, "A designator");
        var values = RfPorts.ValuesOfNew(reference, on.Components);
        foreach (var (key, value) in properties ?? [])
        {
            values = values.Set(Parameter(definition, name, key, value).Name, value.Trim());
        }

        var at = x is { } px && y is { } py ? Snap(px, py) : FreePlace(view, on, reference, turned);
        var instance = new ComponentInstance(ObjectId.NewId(), reference, name, at, turned, values);
        return ($"place {name}", new SchematicChange(new AddObjects(on.Id, [instance])), after =>
        {
            var placed = after.Describe(after.Document.GetSheet(on.Id), instance);
            var missing = definition.Parameters.Where(p => p.Required && definition.ValueOf(p.Name, values) is null).Select(p => p.Name).ToList();
            var covered = view.BodyOf(instance) is { } body
                ? on.Components.Where(c => view.BodyOf(c) is { } other && Overlap(body, other)).Select(c => c.Designator).ToList()
                : [];
            return new
            {
                Placed = placed,
                Missing = missing.Count > 0 ? $"Needs a value for {string.Join(", ", missing)}: use set_property." : null,
                Warning = covered.Count > 0 ? $"It lies over {string.Join(", ", covered)}. Move it with move_objects." : null,
            };
        });
    });

    [McpServerTool(Name = "connect_pins", Title = "Connect pins", Destructive = false, OpenWorld = false)]
    [Description("Joins two or more pins into one net with wires, which find their own way around parts and never touch other nets. Pins are written as part and pin: R1.2, U1.out, V1.+.")]
    public Task<string> ConnectPins(
        [Description("The pins to join, such as [\"V1.+\", \"R1.1\"]. Each is connected to the one before it.")] string[] pins,
        [Description("The sheet's name or id; needed only when several sheets have parts with these names.")] string? sheet = null) => context.EditAsync(view =>
    {
        if (pins is not { Length: >= 2 })
        {
            throw new ToolException("Give at least two pins.");
        }

        var ends = pins.Select(p => view.Pin(p, sheet)).ToList();
        if (ends.Find(p => p.Sheet.Id != ends[0].Sheet.Id) is { } elsewhere)
        {
            throw new ToolException($"{ends[0]} is on {ends[0].Sheet.Name} and {elsewhere} on {elsewhere.Sheet.Name}. A wire stays on one sheet; use global labels to join nets of two sheets.");
        }

        var on = ends[0].Sheet;
        var document = view.Document;
        var edits = ImmutableArray.CreateBuilder<SchematicEdit>();
        for (var i = 1; i < ends.Count; i++)
        {
            var current = document.GetSheet(on.Id);
            var path = WireRouter.Route(current, ends[i - 1].At, ends[i].At, view.Pins, view.BodyOf)
                ?? throw new ToolException($"There is no way for a wire from {ends[i - 1]} to {ends[i]}. Move the parts further apart, or give both pins the same label with add_net_label.");
            if (path.Count > 0)
            {
                var wires = PlaceWires.Plan(current, path);
                document = wires.Apply(document);
                edits.Add(wires);
            }
        }

        if (edits.Count == 0)
        {
            throw new ToolException($"These pins are connected already{(view.NetOf(ends[0]) is { } there ? $", on net {there.Name}" : "")}.");
        }

        RequireOnlyJoined(view, new CircuitView(document, context.Host.Library), ends);
        return ($"connect {string.Join(" to ", ends)}", new SchematicChange(new CompositeEdit("Add wires", edits.ToImmutable())), after =>
        {
            var net = after.NetOf(ends[0]);
            return new { Net = net?.Name, Pins = net is null ? null : after.PinNames(net).Union(ends.Select(e => e.ToString()), StringComparer.OrdinalIgnoreCase), Note = Shorted(view, ends) };
        });
    });

    [McpServerTool(Name = "add_net_label", Title = "Add net label", Destructive = false, OpenWorld = false)]
    [Description("Names the net at a pin. Pins with the same label are connected without a wire; the name 0 or GND is ground. Label the nets you want to find in the results, such as out for V(out). A name such as D[7:0] is a bus of eight nets, for a pin that is a bus; D[3] is one of its nets.")]
    public Task<string> AddNetLabel(
        [Description("The pin whose net gets the name, such as R1.2.")] string pin,
        [Description("The net's name, without spaces.")] string name,
        [Description("Join the nets with this name on every sheet instead of on this one only.")] bool global = false,
        [Description("The sheet's name or id; needed only when several sheets have a part with this name.")] string? sheet = null) => context.EditAsync(view =>
    {
        var at = view.Pin(pin, sheet);
        name = ToolContext.OneLine(name, "A net name");
        if (name.Any(char.IsWhiteSpace))
        {
            throw new ToolException($"'{name}' is not a net name; it must not have spaces.");
        }

        var scope = global ? LabelScope.Global : LabelScope.Local;
        if (at.Sheet.Labels.Any(l => l.Anchor == at.At && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase) && l.Scope == scope))
        {
            throw new ToolException($"{at} has the label {name} already.");
        }

        var label = new NetLabel(ObjectId.NewId(), at.At, name, scope);
        return ($"label {at} {name}", new SchematicChange(new AddObjects(at.Sheet.Id, [label])), after =>
        {
            var net = after.NetOf(at);
            return new
            {
                Id = label.Id.ToString(),
                Net = net?.Name,
                Pins = net is null ? null : after.PinNames(net),
                Note = net is not null && !net.IsGround && !string.Equals(net.Name, name, StringComparison.OrdinalIgnoreCase) ? $"The net has another label too, and is called {net.Name}." : null,
            };
        });
    });

    [McpServerTool(Name = "set_property", Title = "Set property", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Sets a parameter of a part, such as value, ac or model; or its name with the property designator, which also changes the name where measurements and plots use it.")]
    public Task<string> SetPropertyOf(
        [Description("The part, such as R1.")] string part,
        [Description("The parameter's name (search_library lists them), or designator.")] string name,
        [Description("The value, such as 4k7, {R*2} or PULSE(0 1 0 1n 1n 5u 10u); null removes it. M and Meg are mega, m is milli.")] string? value,
        [Description("The sheet's name or id; needed only when several sheets have a part with this name.")] string? sheet = null) => context.EditAsync(view =>
    {
        var (on, component) = view.Part(part, sheet);
        if (string.Equals(name, "designator", StringComparison.OrdinalIgnoreCase))
        {
            var renamed = ToolContext.OneLine(value, "A designator");
            var rename = NameChange.For(new SetDesignator(on.Id, component.Id, renamed), view.Document, context.Host.Library, context.Backend().Dialect);
            return ($"rename {component.Designator} to {renamed}", rename, After);
        }

        if (view.Catalog.Find(component.Definition.ToString())?.For(component.Properties) is not { } definition)
        {
            throw new ToolException($"The part {component.Definition} of {component.Designator} is in no library here, so its parameters are not known.");
        }

        var parameter = value is null ? name : Parameter(definition, component.Designator, name, value).Name;
        if (value is null && !component.Properties.ContainsKey(name))
        {
            throw new ToolException($"{component.Designator} has no value for {name}.");
        }

        return ($"set {component.Designator} {parameter}", new SchematicChange(new SetProperty(on.Id, component.Id, parameter, value?.Trim())), After);

        object After(CircuitView after)
        {
            var sheetAfter = after.Document.GetSheet(on.Id);
            var changed = sheetAfter.Get<ComponentInstance>(component.Id);
            return new { Part = changed.Designator, Properties = changed.Properties.ToDictionary(p => p.Key, p => p.Value) };
        }
    });

    [McpServerTool(Name = "move_objects", Title = "Move objects", Destructive = false, OpenWorld = false)]
    [Description("Moves parts, labels or directives by an offset. The wires on them stay attached.")]
    public Task<string> Move(
        [Description("Parts by name (R1), or anything on the sheet by id.")] string[] objects,
        [Description("How far to the right, in grid units (a grid step is 16; other values are rounded).")] int dx,
        [Description("How far down.")] int dy,
        [Description("The sheet's name or id; needed only when several sheets have parts with these names.")] string? sheet = null) => context.EditAsync(view =>
    {
        var (on, ids, names) = Objects(view, objects, sheet);
        var delta = Snap(dx, dy);
        if (delta == GridPoint.Origin)
        {
            throw new ToolException("That moves nothing: a grid step is 16.");
        }

        var edit = DragObjects.Plan(on, ids, delta, view.Pins);
        var moved = new CircuitView(edit.Apply(view.Document), context.Host.Library);
        return ($"move {names}", new SchematicChange(edit), after =>
        {
            var sheetAfter = after.Document.GetSheet(on.Id);
            var joined = !SameNets(view, moved);
            return new
            {
                Moved = ids.Select(id => sheetAfter.Find(id)).OfType<ComponentInstance>().Select(c => after.Describe(sheetAfter, c)),
                Warning = joined ? "The move changed what is connected: something now touches another net. Check get_connectivity, or move it on." : null,
            };
        });
    });

    [McpServerTool(Name = "delete_objects", Title = "Delete objects", Destructive = true, OpenWorld = false)]
    [Description("Deletes parts, wires, labels or directives. The wires that went to a deleted part stay unless they are listed too.")]
    public Task<string> Delete(
        [Description("Parts by name (R1), or anything on the sheet by id. get_sheet lists the ids, with wires those of wires.")] string[] objects,
        [Description("The sheet's name or id; needed only when several sheets have parts with these names.")] string? sheet = null) => context.EditAsync(view =>
    {
        var (on, ids, names) = Objects(view, objects, sheet);
        return ($"delete {names}", new SchematicChange(new RemoveObjects(on.Id, ids)), _ => new { Deleted = ids.Length });
    });

    [McpServerTool(Name = "add_directive", Title = "Add directive", Destructive = false, OpenWorld = false)]
    [Description("Puts SPICE text on the sheet: .func, .ic, .nodeset, .global or .temp. Parameters and models are not text on the sheet: use set_parameter and set_model; .param and .model lines given here go there too. Analyses, sweeps, measurements and options belong in a profile (upsert_profile). In SPICE text M is milli and Meg is mega.")]
    public Task<string> AddDirective(
        [Description("One directive per line, such as .ic V(out)=0; a line that starts with + continues the one before.")] string text,
        [Description("The sheet's name or id; not needed when the project has one sheet.")] string? sheet = null) => context.EditAsync(view =>
    {
        var on = view.Sheet(sheet);
        var lines = (text ?? "").ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || lines[0][0] == '+')
        {
            throw new ToolException("Give at least one directive.");
        }

        foreach (var line in lines.Where(l => l[0] != '+'))
        {
            var card = line.Split([' ', '\t'], 2)[0].ToLowerInvariant();
            if (!AllowedDirectives.Contains(card))
            {
                throw new ToolException($"'{card}' cannot be placed with this tool; it takes {string.Join(", ", AllowedDirectives)}. Analyses and measurements go in a profile (upsert_profile); anything else the user has to place.");
            }
        }

        if (lines.Exists(l => l.Any(char.IsControl)) || NamesFile(string.Concat(lines.Select(l => l.TrimStart('+')))))
        {
            throw new ToolException("A directive from an agent cannot name a file.");
        }

        var bounds = BoundsOf(view, on);
        var anchor = bounds is { } b ? Snap(b.Min.X, b.Max.Y + (4 * Step) + (on.Directives.Count() * 2 * Step)) : GridPoint.Origin;
        var directive = new Directive(ObjectId.NewId(), anchor, string.Join('\n', lines));
        var add = new AddObjects(on.Id, [directive]);
        var moved = new MoveDefinitions([directive.Id], Replace: true).Move(add.Apply(view.Document));
        return ("add directive", new SchematicChange(moved.IsEmpty ? add : new CompositeEdit(add.Label, [add, new MoveDefinitions([directive.Id], Replace: true)])), after =>
        {
            var placed = after.Document.GetSheet(on.Id).Find(directive.Id) as Directive;
            return new { Id = placed?.Id.ToString(), placed?.Text, SetParameters = SchematicTools.Any(moved.Parameters), SetModels = SchematicTools.Any(moved.Models) };
        });
    });

    [McpServerTool(Name = "set_parameter", Title = "Set parameter", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Gives a sheet a parameter, changes its value, or removes it. Part values, sweeps and other parameters use it by name, as {Rload*2}. When the sheet is a block, a parameter with a number for its value can be set per block. get_sheet lists the parameters.")]
    public Task<string> SetParameter(
        [Description("The name, such as Rload.")] string name,
        [Description("A number, such as 4k7, or an expression of other parameters. M and Meg are mega and m is milli, as in part values. Leave it out to remove the parameter.")] string? value = null,
        [Description("What it is for. Left out, the one it has stays.")] string? comment = null,
        [Description("The sheet's name or id; not needed when the project has one sheet.")] string? sheet = null) => context.EditAsync(view =>
    {
        var on = view.Sheet(sheet);
        name = ToolContext.OneLine(name, "The name");
        var known = on.FindParameter(name);
        if (value is null)
        {
            return ($"delete parameter {name}", new SchematicChange(new SetSheetParameter(on.Id, name, null)), _ => new { Deleted = name, Sheet = on.Name });
        }

        value = ToolContext.OneLine(value, $"The value of {name}");
        if (NamesFile(value))
        {
            throw new ToolException("A parameter from an agent cannot name a file.");
        }

        var parameter = new SheetParameter(known?.Name ?? name, value) { Comment = comment is null ? known?.Comment : ToolContext.OneLine(comment, "The comment") };
        return ($"set {parameter.Name}", new SchematicChange(new SetSheetParameter(on.Id, known?.Name, parameter)), _ => new { parameter.Name, parameter.Value, parameter.Comment, Sheet = on.Name });
    });

    [McpServerTool(Name = "couple_inductors", Title = "Couple inductors", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Couples inductors magnetically, as the windings of a transformer (a SPICE K line), changes how strongly, or takes the coupling away. The first pin of each inductor is its dotted end. get_sheet lists the couplings.")]
    public Task<string> CoupleInductors(
        [Description("Two or more inductors of one sheet, such as [\"L1\", \"L2\"]. Every two of them are coupled alike.")] string[] inductors,
        [Description("The coupling coefficient k from -1 to 1, such as 0.99, or a parameter such as {k}; the mutual inductance is k*sqrt(L1*L2). Leave it out to remove the coupling between them.")] string? coefficient = null,
        [Description("The sheet's name or id; needed only when several sheets have parts with these names.")] string? sheet = null) => context.EditAsync(view =>
    {
        if (inductors is not { Length: >= 2 })
        {
            throw new ToolException("Give at least two inductors.");
        }

        var (on, ids, names) = Objects(view, inductors, sheet);
        if (ids.Select(on.Find).FirstOrDefault(o => o is not ComponentInstance part || !CouplingChecks.IsInductor(part, view.Catalog)) is { } other)
        {
            throw new ToolException($"{other.Describe()} is not an inductor.");
        }

        var known = on.Couplings.Find(c => c.Inductors.ToHashSet().SetEquals(ids));
        if (coefficient is null)
        {
            return known is null
                ? throw new ToolException($"There is no coupling of just {names}. get_sheet lists the couplings.")
                : ($"uncouple {names}", new SchematicChange(new SetCoupling(on.Id, known.Id, null)), _ => new { Deleted = known.Name, Sheet = on.Name });
        }

        coefficient = ToolContext.OneLine(coefficient, "The coefficient");
        if (NamesFile(coefficient))
        {
            throw new ToolException("A coefficient from an agent cannot name a file.");
        }

        var coupling = known is null ? new InductorCoupling(ObjectId.NewId(), SetCoupling.NextName(view.Document), ids, coefficient) : known with { Coefficient = coefficient };
        return ($"couple {names}", new SchematicChange(new SetCoupling(on.Id, coupling.Id, coupling)),
            _ => new { coupling.Name, Inductors = coupling.Inductors.Select(id => on.Find(id)!.Describe()), coupling.Coefficient, Sheet = on.Name });
    });

    [McpServerTool(Name = "set_model", Title = "Set model", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Adds a .model or .subckt to the project's library, or replaces the one with the same name. Every sheet can use it: name it in the model property of a part. get_project lists the models.")]
    public Task<string> SetModel(
        [Description("The SPICE text of one model, such as .model QN NPN(IS=14f BF=250); lines that start with + continue the one before. In SPICE text M is milli and Meg is mega.")] string text) => context.EditAsync(view =>
    {
        text = (text ?? "").ReplaceLineEndings("\n").Trim();
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\t')) || ProjectModel.Read(text, out var rest) is not [var model] || rest.Length > 0)
        {
            throw new ToolException("Give the text of one .model or one .subckt with its .ends, and nothing else.");
        }

        var lines = text.Split('\n').Select(l => l.Trim()).ToList();
        if (lines.Find(l => l.StartsWith('.') && !ModelCards.Contains(l.Split([' ', '\t', '('], 2)[0].ToLowerInvariant())) is { } other)
        {
            throw new ToolException($"'{other.Split([' ', '\t'], 2)[0]}' cannot be in a model from an agent; it takes {string.Join(", ", ModelCards)}.");
        }

        if (NamesFile(string.Concat(lines.Select(l => l.TrimStart('+')))))
        {
            throw new ToolException("A model from an agent cannot name a file.");
        }

        var known = view.Document.Models.Find(m => m.IsSame(model));
        if (known is not null)
        {
            _ = ProjectModel.Read(known.Text, out var kept);
            if (kept.Length > 0)
            {
                throw new ToolException($"The user wrote other lines with {known.Name} in the models file, so only the user can change it.");
            }
        }

        return ($"set model {model.Name}", new SchematicChange(new SetModel(known, model)), _ => new { model.Name, Kind = model.IsSubcircuit ? "subcircuit" : model.Type, Replaced = known is null ? (bool?)null : true });
    });

    [McpServerTool(Name = "delete_model", Title = "Delete model", Destructive = true, OpenWorld = false)]
    [Description("Takes a model or subcircuit out of the project's library.")]
    public Task<string> DeleteModel(
        [Description("Its name, as get_project lists it.")] string name) => context.EditAsync(view =>
    {
        var found = view.Document.Models.Where(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
        {
            throw new ToolException(view.Document.Models.IsEmpty ? "The project has no models of its own." : $"The project has no model '{name}'. It has: {string.Join(", ", view.Document.Models.Select(m => m.Name))}.");
        }

        return ($"delete model {found[0].Name}", new SchematicChange(new CompositeEdit($"Delete model {found[0].Name}", [.. found.Select(m => new SetModel(m, null))])), _ => new { Deleted = found[0].Name });
    });

    /// <summary>The parameter to set; refuses names the part does not have and values it does not take.</summary>
    private static ParameterDefinition Parameter(ComponentDefinition definition, string designator, string name, string value)
    {
        var parameter = definition.FindParameter(name) ?? throw new ToolException(definition.Parameters.IsEmpty
            ? $"{definition.Reference} has no parameters."
            : $"{definition.Reference} has no parameter '{name}'. It has: {string.Join(", ", definition.Parameters.Select(p => p.Name))}.");
        ToolContext.OneLine(value, $"The value of {name}");

        // A model file or a waveform from a file would let an agent read files outside the project.
        if (parameter.Name.Equals(ComponentDefinition.ModelFileParameter, StringComparison.OrdinalIgnoreCase) || NamesFile(value))
        {
            throw new ToolException($"{designator}: only the user can choose a file. Use a value without one.");
        }

        var line = definition.Render(ObjectId.Empty, designator, [.. definition.Pins.Select((_, i) => $"n{i}")], new Dictionary<string, string> { [parameter.Name] = value });
        return line.Diagnostics.FirstOrDefault(d => d.Code == LibraryCodes.InvalidParameter) is { } problem ? throw new ToolException(problem.Message) : parameter;
    }

    private static bool NamesFile(string text) => text.Replace(" ", "", StringComparison.Ordinal).Contains("file=", StringComparison.OrdinalIgnoreCase);

    private static (Sheet Sheet, ImmutableArray<ObjectId> Ids, string Names) Objects(CircuitView view, string[] objects, string? sheet)
    {
        if (objects is not { Length: > 0 })
        {
            throw new ToolException("Say what: parts by name, or anything by id.");
        }

        var found = objects.Distinct(StringComparer.OrdinalIgnoreCase).Select(o => ObjectId.TryParse(o, out var id)
            ? view.Document.FindSheetOf(id) is { } on ? (Sheet: on, Item: on.Find(id)!) : throw new ToolException($"There is nothing with the id {o}.")
            : view.Part(o, sheet) is var (partSheet, part) ? (Sheet: partSheet, Item: part) : default).ToList();
        if (found.Exists(f => f.Sheet.Id != found[0].Sheet.Id))
        {
            throw new ToolException("These are not all on one sheet. Do one sheet at a time.");
        }

        var names = found.Count <= 4 ? string.Join(", ", found.Select(f => f.Item.Describe())) : $"{found.Count} items";
        return (found[0].Sheet, [.. found.Select(f => f.Item.Id).Distinct()], names);
    }

    private static GridPoint Snap(int x, int y)
    {
        if (Math.Abs((long)x) > MaxCoordinate || Math.Abs((long)y) > MaxCoordinate)
        {
            throw new ToolException($"Positions go up to {MaxCoordinate}.");
        }

        return new((int)Math.Round(x / (double)Step) * Step, (int)Math.Round(y / (double)Step) * Step);
    }

    private static bool Overlap(GridRect a, GridRect b) => a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y;

    private static GridRect? BoundsOf(CircuitView view, Sheet sheet) => GridRect.Bounds(sheet.Objects.Values.SelectMany(o => o switch
    {
        ComponentInstance c => view.BodyOf(c) is { } body ? [body.Min, body.Max] : new[] { c.Position },
        Wire w => [w.A, w.B],
        NetLabel l => [l.Anchor],
        Port p => [p.Anchor],
        BusTap t => [t.BusEnd, t.NetEnd],
        Directive d => [d.Anchor],
        TextItem t => [t.Anchor],
        _ => [],
    }));

    /// <summary>To the right of everything, with the top of the part in line with the top of the rest.</summary>
    private static GridPoint FreePlace(CircuitView view, Sheet sheet, ComponentRef reference, Orientation orientation)
    {
        if (BoundsOf(view, sheet) is not { } used)
        {
            return GridPoint.Origin;
        }

        var body = view.BodyOf(new ComponentInstance(ObjectId.Empty, reference, "X", GridPoint.Origin, orientation, PropertyBag.Empty)) ?? new GridRect(GridPoint.Origin, GridPoint.Origin);
        return Snap(used.Max.X + Gap - body.Min.X, used.Min.Y - body.Min.Y);
    }

    /// <summary>The router promises this; an agent cannot see a wrong connection, so it is checked before the edit is made.</summary>
    private static void RequireOnlyJoined(CircuitView before, CircuitView after, List<PlacedPin> joined)
    {
        // A bus is joined net by net.
        var pins = joined.Select(before.WholePin).ToList();
        if (pins.Find(p => p.Count != pins[0].Count) is { } other)
        {
            throw new ToolException($"{joined[0]} and {other[0]} cannot be joined: one has {Count(pins[0])} and the other {Count(other)}.");
        }

        for (var place = 0; place < pins[0].Count; place++)
        {
            var expected = pins.Select(p => before.NetOf(p[place])).OfType<Schematic.Connectivity.Net>().Distinct().SelectMany(n => n.Pins).ToHashSet();
            if (after.NetOf(pins[0][place]) is not { } net || !net.Pins.ToHashSet().SetEquals(expected))
            {
                throw new ToolException($"A wire between {string.Join(" and ", joined)} would touch another net. Move the parts further apart, or give the pins the same label with add_net_label.");
            }
        }

        static string Count(IReadOnlyList<PlacedPin> pins) => pins.Count == 1 ? "1 net" : $"{pins.Count} nets";
    }

    private static bool SameNets(CircuitView before, CircuitView after)
    {
        static HashSet<string> Groups(CircuitView view) => [.. view.Connectivity.Nets.Where(n => n.Pins.Length > 0).Select(n => string.Join(' ', n.Pins.Select(p => p.ToString()).Order(StringComparer.Ordinal)))];
        return Groups(before).SetEquals(Groups(after));
    }

    /// <summary>Two nets with names of their own became one, which may not be what was meant.</summary>
    private static string? Shorted(CircuitView before, List<PlacedPin> ends)
    {
        var named = ends.Select(p => before.NetOf(p)).OfType<Schematic.Connectivity.Net>()
            .Where(n => n.NameSource != Schematic.Connectivity.NetNameSource.Auto).Select(n => n.IsGround ? "ground" : n.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return named.Count > 1 ? $"This joined nets with different names: {string.Join(" and ", named)}." : null;
    }
}
