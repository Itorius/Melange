using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Schematics;
using Melange.Formats.LTspice.Symbols;
using Melange.Library;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;

namespace Melange.IO.Import;

/// <summary>An imported project, not saved anywhere yet, and what the import left out or changed.</summary>
/// <param name="Project">The project.</param>
/// <param name="Report">
/// Warnings for what may simulate differently, infos for the rest. They point at the objects made and at lines of the file.
/// </param>
public sealed record ImportResult(Project Project, IReadOnlyList<Diagnostic> Report);

/// <summary>
/// Makes a Melange project from an LTspice schematic (docs/architecture/07-file-formats.md, "Interop"). Coordinates
/// carry over 1:1. Symbols become <c>ltspice:</c> parts, which the LTspice library source resolves; flags become
/// grounds, labels and ports; analyses become profiles and other directives stay on the sheet as written. A symbol that
/// stands for another schematic next to it becomes a block, and that schematic a sheet of the project.
/// </summary>
public static partial class AscImporter
{
    public const string UnreadableLineCode = "import.unreadable-line";
    public const string UnknownSymbolCode = "import.unknown-symbol";
    public const string AttributeCode = "import.attribute";
    public const string ValueCode = "import.value";
    public const string AnalysisCode = "import.analysis";
    public const string FileReferenceCode = "import.file-reference";
    public const string BusCode = "import.bus";
    public const string AppearanceCode = "import.appearance";
    public const string BlockCode = "import.block";
    public const string WireCode = "import.wire";

    /// <summary>The library source of LTspice's own symbols.</summary>
    public const string LTspiceSource = "ltspice";

    private static readonly ComponentRef Ground = new("melange-basic", "ground");

    /// <param name="asc">The schematic as read.</param>
    /// <param name="name">The project's name.</param>
    /// <param name="catalog">Knows the parts of the LTspice library, to check and split values; parts it lacks are imported and reported.</param>
    /// <param name="file">The <c>.asc</c> file, for the report and for files the schematic names relative to itself; null when there is none.</param>
    /// <param name="fileExists">Replaces <see cref="File.Exists(string)"/> (for tests).</param>
    /// <param name="readFile">Replaces <see cref="File.ReadAllBytes(string)"/> (for tests), for the schematics used as blocks and their symbols.</param>
    public static ImportResult Import(AscSchematic asc, string name, IComponentCatalog catalog, string? file = null,
        Func<string, bool>? fileExists = null, Func<string, byte[]>? readFile = null)
    {
        ArgumentNullException.ThrowIfNull(asc);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(catalog);
        file = file is null ? null : Path.GetFullPath(file);
        var report = new List<Diagnostic>();
        var blocks = new AscBlocks(name, file, fileExists ?? File.Exists, readFile ?? File.ReadAllBytes, report,
            (child, sheetName, path, pins, all) => new SheetImport(child, sheetName, catalog, path, all, report, pins).Import().Sheet);
        var (sheet, profiles) = new SheetImport(asc, name, catalog, file, blocks, report, pins: null).Import();
        var project = new Project(name)
        {
            Schematic = new MoveDefinitions().Apply(blocks.Finish(sheet)),
            Profiles = profiles,
            PreferredSimulator = LTspiceSource,
        };
        return new ImportResult(project, [.. report.OrderByDescending(d => d.Severity)]);
    }

    /// <summary>The import of one <c>.asc</c>. <paramref name="pins"/> are those of its symbol when it is used as a block, else null.</summary>
    private sealed class SheetImport(AscSchematic asc, string name, IComponentCatalog catalog, string? file, AscBlocks blocks, List<Diagnostic> report, IReadOnlyList<AsyPin>? pins)
    {
        private readonly List<SheetObject> _objects = [];
        private readonly List<(ObjectId Part, string Designator, GridPoint Position)> _pins = [];
        private readonly List<(ObjectId Part, string Text, GridPoint Position)> _busPins = [];
        private readonly string? _folder = Path.GetDirectoryName(file);

        public (Sheet Sheet, ImmutableList<Analysis.SimulationProfile> Profiles) Import()
        {
            foreach (var skipped in asc.Skipped)
            {
                Report(UnreadableLineCode, skipped.Line, $"Skipped, {skipped.Reason}: {skipped.Text}", warning: true);
            }

            _objects.AddRange(asc.Wires.Where(w => w.A != w.B).Select(w => new Wire(ObjectId.NewId(), w.A, w.B)));
            Flags();
            if (pins is not null)
            {
                Pins(pins);
            }

            Symbols();
            BusTaps();
            CutWiresAcrossParts();
            var profiles = Texts();
            Appearance();
            return (new Sheet(ObjectId.NewId(), name).With(_objects), profiles);
        }

        private void Flags()
        {
            var grounds = 0;
            foreach (var flag in asc.Flags)
            {
                if (flag.IsGround)
                {
                    _objects.Add(new ComponentInstance(ObjectId.NewId(), Ground, "GND" + (++grounds).ToString(CultureInfo.InvariantCulture), flag.Position));
                    continue;
                }

                SheetObject item = flag.PortType is { } type
                    ? new Port(ObjectId.NewId(), flag.Position, flag.Name, type.ToUpperInvariant() switch
                    {
                        "IN" => PortDirection.Input,
                        "OUT" => PortDirection.Output,
                        _ => PortDirection.Bidirectional,
                    })
                    : new NetLabel(ObjectId.NewId(), flag.Position, flag.Name,
                        flag.Name.StartsWith("$G_", StringComparison.OrdinalIgnoreCase) ? LabelScope.Global : LabelScope.Local);
                _objects.Add(item);
            }
        }

        /// <summary>
        /// Gives the nets that the block's symbol has a pin for a port at the place of that pin. LTspice goes by the net's
        /// name alone: whether the flag is drawn as a port does not matter, and other ports are plain names.
        /// </summary>
        private void Pins(IReadOnlyList<AsyPin> pins)
        {
            var places = new Dictionary<string, GridPoint>(StringComparer.OrdinalIgnoreCase);
            foreach (var pin in pins)
            {
                if (!string.IsNullOrWhiteSpace(pin.Name) && !places.TryAdd(pin.Name.Trim(), pin.Position))
                {
                    Report(BlockCode, null, $"The symbol has two pins {pin.Name}; only the first is used.", warning: true);
                }
            }

            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _objects.Count; i++)
            {
                switch (_objects[i])
                {
                    case Port port when places.TryGetValue(port.Name, out var place):
                        _objects[i] = port with { Pin = place };
                        found.Add(port.Name);
                        break;
                    case NetLabel { Scope: LabelScope.Local } label when places.TryGetValue(label.Name, out var place):
                        _objects[i] = new Port(label.Id, label.Anchor, label.Name) { Pin = place };
                        found.Add(label.Name);
                        break;
                    case Port port:
                        _objects[i] = new NetLabel(port.Id, port.Anchor, port.Name);
                        break;
                }
            }

            var added = 0;
            foreach (var pin in places.Keys.Where(p => !found.Contains(p)))
            {
                // The nets of a bus are found by their names, also when the schematic has no bus written like the pin.
                if (BusName.TryParse(pin, out var bus))
                {
                    var nets = _objects.Select(o => o switch { NetLabel l => l.Name, Port p => p.Name, _ => null }).OfType<string>()
                        .SelectMany(n => BusName.TryParse(n, out var other) ? other.Nets : [n]).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (bus.Nets.Any(nets.Contains))
                    {
                        var free = new GridPoint(asc.Wires.SelectMany(w => new[] { w.A.X, w.B.X }).Concat(asc.Flags.Select(f => f.Position.X)).Min() - 160, 64 * added++);
                        _objects.Add(new Port(ObjectId.NewId(), free, pin, PortDirection.Bidirectional) { Pin = places[pin] });
                        continue;
                    }
                }

                Report(BlockCode, null, $"The symbol has a pin {pin}, but the schematic has no net with that name, so the block has no such pin.", warning: true);
            }
        }

        private void Symbols()
        {
            var used = new HashSet<string>(asc.Symbols.Select(s => s.Attribute("InstName")?.Trim() ?? ""), StringComparer.OrdinalIgnoreCase);
            foreach (var symbol in asc.Symbols)
            {
                // Symbols in a subfolder are written with a backslash.
                var part = symbol.Name.Replace('\\', '/').Trim().Trim('/');
                if (part.Length == 0)
                {
                    Report(UnreadableLineCode, symbol.Line, "Skipped, a symbol without a name.", warning: true);
                    continue;
                }

                var reference = new ComponentRef(LTspiceSource, part.Trim());
                var block = _folder is null ? null : blocks.Find(_folder, part);
                var definition = block is null ? catalog.Find(reference.ToString()) : null;
                var own = _folder is not null && blocks.FileExists(Path.Combine(_folder, symbol.Name.Replace('\\', Path.DirectorySeparatorChar) + ".asy"));
                if (definition is not null && definition.Name != reference.Name)
                {
                    // The library has a symbol of that name in another folder; LTspice looks next to the schematic first.
                    definition = own ? null : definition;
                    reference = definition is null ? reference : new ComponentRef(LTspiceSource, definition.Name);
                }

                // LTspice goes by the part's own prefix, if it has one.
                string? prefix = null;
                if (definition is not null && symbol.Attribute("Prefix")?.Trim() is { Length: > 0 } given && given != "\"\"")
                {
                    if (given[..1].Equals(definition.SpicePrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        prefix = "";
                    }
                    else if (definition.WithPrefix?.Invoke(given) is { } other)
                    {
                        (prefix, definition) = (given, other);
                    }
                }

                var designator = symbol.Attribute("InstName")?.Trim();
                if (designator is null)
                {
                    designator = Designators.Next(definition?.SpicePrefix ?? "X", used);
                    used.Add(designator);
                }

                var id = ObjectId.NewId();
                if (!Orientation.TryParse(symbol.Orientation, out var orientation))
                {
                    Report(UnreadableLineCode, symbol.Line, $"{designator} has the unknown orientation {symbol.Orientation} and is placed unturned.", warning: true, id);
                }

                void AddPins(IEnumerable<GridPoint> positions) =>
                    _pins.AddRange(positions.Select(p => (id, designator, symbol.Position + orientation.Apply(p))));

                if (block?.Sheet is { } sheet)
                {
                    AddPins(block.Symbol.Pins.Select(p => p.Position));
                    _busPins.AddRange(block.Symbol.Pins.Where(p => BusName.TryParse(p.Name?.Trim(), out _)).Select(p => (id, $"{p.Name!.Trim()} of {designator}", symbol.Position + orientation.Apply(p.Position))));
                    _objects.Add(new ComponentInstance(id, ComponentRef.ForSheet(sheet), designator, symbol.Position, orientation, Parameters(symbol, block.Symbol, designator, id)));
                    continue;
                }

                var properties = Properties(symbol, designator, definition, prefix, id);
                _objects.Add(new ComponentInstance(id, reference, designator, symbol.Position, orientation, properties));
                if (block is not null)
                {
                    Report(BlockCode, symbol.Line, $"{designator} is left without contents: {block.Problem}", warning: true, id);
                }
                else if (definition is null)
                {
                    Report(UnknownSymbolCode, symbol.Line, own
                        ? $"{designator} uses the symbol file {symbol.Name}.asy next to the schematic, which does not stand for a schematic; Melange cannot use it yet."
                        : $"{designator} uses the symbol {symbol.Name}, which is not in the LTspice library on this computer.", warning: true, id);
                }
                else
                {
                    AddPins(definition.Pins.Select(p => p.Position));

                    // What the netlist would say about the values, while it is clear where they come from.
                    var nodes = Enumerable.Repeat("0", definition.Pins.Length).ToList();
                    foreach (var problem in definition.Render(id, definition.SpicePrefix + "1", nodes, properties).Diagnostics.Where(d => d.IsError && d.Code != LibraryCodes.MissingParameter))
                    {
                        Report(ValueCode, symbol.Line, $"{designator}: {problem.Message[(problem.Message.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim()}", warning: true, id);
                    }
                }
            }
        }

        /// <summary>
        /// Taps without a number, because in LTspice they are only drawn: the label of a wire says which net it is. The end on
        /// a bus comes first.
        /// </summary>
        private void BusTaps()
        {
            var buses = SheetBuses.Compute(new Sheet(ObjectId.Empty, name).With(_objects), NoPins.Instance);
            bool IsOnBus(GridPoint at) => _objects.OfType<Wire>().Any(w => w.Segment.Contains(at) && buses.IsBus(w.Id));
            _objects.AddRange(asc.BusTaps.Where(t => t.A != t.B).Select(t => IsOnBus(t.B) && !IsOnBus(t.A) ? new BusTap(ObjectId.NewId(), t.B, t.A, null) : new BusTap(ObjectId.NewId(), t.A, t.B, null)).ToList());

            // In LTspice a wire is a bus only by its name; any other is one node, also at a pin that is a bus.
            foreach (var (part, text, at) in _busPins)
            {
                var wires = _objects.OfType<Wire>().Where(w => w.Segment.Contains(at)).ToList();
                if (wires.Count > 0 && !wires.Exists(w => buses.IsBus(w.Id)))
                {
                    Report(BusCode, null, $"The wire at {text} has no label of a bus. LTspice joins all nets of the pin there; Melange keeps them apart.", warning: true, part);
                }
            }
        }

        private sealed class NoPins : IPinResolver
        {
            public static NoPins Instance { get; } = new();

            public ResolvedPins? Resolve(ComponentInstance component) => null;
        }

        /// <summary>
        /// LTspice drops the stretch of a wire that runs from one pin of a part straight to another pin of it, which
        /// would short the part. Its own files have such wires cut already; those of other programs may not.
        /// </summary>
        private void CutWiresAcrossParts()
        {
            var points = _pins.Select(p => p.Position)
                .Concat(asc.Wires.SelectMany(w => new[] { w.A, w.B }))
                .Concat(asc.Flags.Select(f => f.Position))
                .Distinct().ToList();
            for (var i = _objects.Count - 1; i >= 0; i--)
            {
                if (_objects[i] is not Wire wire || !_pins.Where(p => Touches(wire, p.Position)).GroupBy(p => p.Part).Any(g => g.Skip(1).Any()))
                {
                    continue;
                }

                var stops = points.Where(p => Touches(wire, p)).OrderBy(p => Math.Abs(p.X - wire.A.X) + Math.Abs(p.Y - wire.A.Y)).ToList();
                var pieces = new List<Wire>();
                var start = stops[0];
                for (var s = 1; s < stops.Count; s++)
                {
                    var (from, to) = (stops[s - 1], stops[s]);
                    var ends = _pins.Where(p => p.Position == from).ToList();
                    if (ends.FirstOrDefault(p => _pins.Exists(q => q.Part == p.Part && q.Position == to)) is not { Designator: { } designator } cut)
                    {
                        continue;
                    }

                    Report(WireCode, null, $"The wire that shorts two pins of {designator} at ({from.X}, {from.Y}) is left out, as LTspice does.", warning: false, cut.Part);
                    if (start != from)
                    {
                        pieces.Add(new Wire(ObjectId.NewId(), start, from));
                    }

                    start = to;
                }

                if (start != stops[^1])
                {
                    pieces.Add(new Wire(ObjectId.NewId(), start, stops[^1]));
                }

                _objects.RemoveAt(i);
                _objects.InsertRange(i, pieces);
            }

            static bool Touches(Wire wire, GridPoint point) => point == wire.A || point == wire.B || wire.Segment.ContainsInInterior(point);
        }

        /// <summary>
        /// The parameters of a block: LTspice prints Value, Value2, SpiceLine and SpiceLine2 one after the other as
        /// <c>name=value</c>, and those of the symbol file where the schematic has none.
        /// </summary>
        private PropertyBag Parameters(AscSymbol symbol, AsySymbol file, string designator, ObjectId id)
        {
            string[] printed = ["Value", "Value2", "SpiceLine", "SpiceLine2"];
            foreach (var (attribute, text) in symbol.Attributes.Where(a => !string.IsNullOrWhiteSpace(a.Value) && a.Value.Trim() != "\"\""))
            {
                if (!printed.Concat(["InstName", "Type", "Description"]).Contains(attribute, StringComparer.OrdinalIgnoreCase))
                {
                    Report(AttributeCode, symbol.Line, $"{designator}: the attribute {attribute} ({text.Trim()}) is not carried over.", warning: true, id);
                }
            }

            var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var attribute in printed)
            {
                // LTspice writes "" for a field that was emptied on purpose.
                var raw = symbol.Attributes.TryGetValue(attribute, out var own) ? own : file.Attribute(attribute) ?? "";
                var text = raw.Trim() == "\"\"" ? "" : ParametersWord().Replace(raw.ReplaceLineEndings(" "), "").Trim();
                if (BeforeAssignment().Match(text).Value.Trim() is { Length: > 0 } other)
                {
                    Report(AttributeCode, symbol.Line, $"{designator}: '{other}' in {attribute} is not a parameter and is not carried over.", warning: true, id);
                }

                foreach (var (parameter, value) in BlockParameters.Assignments(text))
                {
                    if (value.Length > 0)
                    {
                        parameters[parameter] = value;
                    }
                }
            }

            return PropertyBag.Create(parameters);
        }

        private PropertyBag Properties(AscSymbol symbol, string designator, ComponentDefinition? definition, string? prefix, ObjectId id)
        {
            var kind = definition?.FindParameter("value")?.Kind ?? ParameterKind.Text;
            bool has(string parameter) => definition?.FindParameter(parameter) is not null;
            var values = new Dictionary<string, string>();
            foreach (var (attribute, raw) in symbol.Attributes.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase))
            {
                // LTspice writes "" for a field that was emptied on purpose.
                var text = raw.Trim() == "\"\"" ? "" : raw.ReplaceLineEndings(" ").Trim();
                switch (attribute.ToUpperInvariant())
                {
                    case "INSTNAME":
                    case var _ when text.Length == 0:
                        break;
                    case "VALUE":
                    case "VALUE2":
                    case "SPICELINE":
                    case "SPICELINE2":
                        values[attribute.ToLowerInvariant()] = WithFiles(text, symbol.Line, id);
                        break;
                    case "MODELFILE" when has(ComponentDefinition.ModelFileParameter):
                    case "SPICEMODEL" when has(ComponentDefinition.ModelFileParameter) && !has("spicemodel") && !has("spiceline"):
                        // The second is a symbol that names its file there (LTspiceSymbolMapper).
                        values[ComponentDefinition.ModelFileParameter] = Resolve(text, symbol.Line, id) ?? text;
                        break;
                    case "SPICEMODEL" when has("spicemodel") || !LibraryFile().IsMatch(text):
                        values["spicemodel"] = text;
                        break;
                    case "PREFIX" when prefix is not null:
                        values[ComponentDefinition.PrefixProperty] = prefix; // empty when it is the symbol's
                        break;
                    case "TYPE" or "DESCRIPTION":
                        // LTspice does not simulate with these; Appearance counts them.
                        break;
                    default:
                        Report(AttributeCode, symbol.Line, $"{designator}: the attribute {attribute} ({text}) is not carried over.", warning: true, id);
                        break;
                }
            }

            // LTspice prints SpiceModel, Value, Value2, SpiceLine and SpiceLine2 one after the other; so does the part's template from value on.
            if (!has("spicemodel") && values.Remove("spicemodel", out var model))
            {
                values["value"] = values.TryGetValue("value", out var after) ? $"{model} {after}" : model;
            }

            // A source with only an AC value (or a resistance, and so on) is 0 V or 0 A in LTspice, unless its symbol has a value.
            if (kind == ParameterKind.SourceValue && values.Count > 0
                && (definition?.FindParameter("value")?.Default is null || symbol.Attribute("Value")?.Trim() == "\"\""))
            {
                values.TryAdd("value", "0");
            }

            if (kind == ParameterKind.SourceValue)
            {
                JoinSplitWaveform(values);
            }

            if (values.TryGetValue("value", out var value) && definition?.FindParameter("value")?.IsEquation(value) != true)
            {
                var (first, rest) = SpiceValues.Split(kind, value);
                values["value"] = first;
                if (rest.Length > 0)
                {
                    values["value2"] = values.TryGetValue("value2", out var second) ? $"{rest} {second}" : rest;
                }
            }

            // LTspice prints a subcircuit's name once when both fields have it.
            if (definition?.SpicePrefix == "X" && has("spiceline") && values.TryGetValue("value2", out var repeated) && repeated == definition.ValueOf("value", values))
            {
                values.Remove("value2");
            }

            return PropertyBag.Create(values.Where(v => v.Value.Length > 0));
        }

        /// <summary>
        /// Puts a waveform that is spread over several fields (<c>SINE(</c> in one, <c>0 1 1k)</c> in the next) into the value:
        /// LTspice only sees the line that the fields make together.
        /// </summary>
        private static void JoinSplitWaveform(Dictionary<string, string> values)
        {
            if (!values.TryGetValue("value", out var joined))
            {
                return;
            }

            var used = new List<string>();
            foreach (var field in (string[])["value2", "spiceline", "spiceline2"])
            {
                if (joined.Count(c => c == '(') <= joined.Count(c => c == ')'))
                {
                    break;
                }

                if (values.TryGetValue(field, out var more))
                {
                    joined = $"{joined} {more}";
                    used.Add(field);
                }
            }

            if (joined.Count(c => c == '(') == joined.Count(c => c == ')'))
            {
                values["value"] = joined;
                used.ForEach(f => values.Remove(f));
            }
        }

        private ImmutableList<Analysis.SimulationProfile> Texts()
        {
            var directives = new AscDirectives(asc.Texts.Where(t => t.IsDirective).Select(t => (t.Line, t.Text)),
                (code, line, message, warning) => Report(code, line, message, warning), isBlock: pins is not null);

            var kept = new List<(AscText Text, string Left)>();
            foreach (var text in asc.Texts)
            {
                if (!text.IsDirective)
                {
                    if (directives.TakeInactiveAnalysis(text.Text))
                    {
                        Report(AnalysisCode, text.Line, $"The switched-off analysis '{text.Text.Trim()}' is a profile of its own.", warning: false);
                    }
                    else if (!string.IsNullOrWhiteSpace(text.Text))
                    {
                        _objects.Add(new TextItem(ObjectId.NewId(), text.Position, text.Text));
                    }

                    continue;
                }

                var (rest, comment) = directives.TakeAnalyses(text.Line, text.Text);
                kept.Add((text, rest));
                if (comment.Length > 0)
                {
                    _objects.Add(new TextItem(ObjectId.NewId(), text.Position, comment));
                }
            }

            var profiles = directives.Profiles();
            foreach (var (text, rest) in kept)
            {
                var left = AscDirectives.TakeSweepsAndMeasurements(rest, ref profiles);
                if (!string.IsNullOrWhiteSpace(left))
                {
                    var id = ObjectId.NewId();
                    _objects.Add(new Directive(id, text.Position, string.Join('\n', left.Split('\n').Select(l => WithIncludes(l, text.Line, id)))));
                }
            }

            if (profiles.IsEmpty && pins is null)
            {
                Report(AnalysisCode, null, "The schematic has no analysis Melange can run; add a simulation profile.", warning: true);
            }

            return profiles;
        }

        /// <summary>What only changes the looks of the sheet, one line for each kind.</summary>
        private void Appearance()
        {
            Count(asc.Shapes.Length, "drawn shape", "drawn shapes", "left out");
            Count(asc.DataFlags.Length, "label showing a simulated value", "labels showing simulated values", "left out");
            Count(asc.Symbols.Count(s => !s.Windows.IsEmpty), "part has moved or hidden texts, which are", "parts have moved or hidden texts, which are", "back in their usual place");
            Count(asc.Symbols.Count(s => s.Attribute("Description") is not null || s.Attribute("Type") is not null), "part has a description or type in its attributes, which is", "parts have a description or type in their attributes, which is", "not kept");
            Count(asc.Texts.Count(t => t.Size != 2 || !t.Alignment.Name.Equals("Left", StringComparison.OrdinalIgnoreCase)), "text has its own size or alignment, which is", "texts have their own size or alignment, which is", "not kept");

            void Count(int count, string one, string many, string what)
            {
                if (count > 0)
                {
                    var verb = one.Contains(',', StringComparison.Ordinal) ? " " : count == 1 ? " was " : " were ";
                    Report(AppearanceCode, null, $"{count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? one : many)}{verb}{what}.", warning: false);
                }
            }
        }

        /// <summary><c>.lib</c> and <c>.include</c> lines, which name files relative to the schematic, get the full path: runs happen in another folder.</summary>
        private string WithIncludes(string line, int number, ObjectId id)
        {
            if (IncludeLine().Match(line) is not { Success: true } match)
            {
                return line;
            }

            return Resolve(match.Groups[2].Value.Trim().Trim('"'), number, id) is { } path ? $"{match.Groups[1].Value} {Quoted(path)}" : line;
        }

        /// <summary><c>file=...</c> in a value, such as a PWL source's points.</summary>
        private string WithFiles(string text, int number, ObjectId id) => FileSetting().Replace(text, m =>
            Resolve(m.Groups[2].Value.Trim('"'), number, id) is { } path ? m.Groups[1].Value + Quoted(path) : m.Value);

        /// <summary>The full path of a file next to the schematic; null to keep the name, for files LTspice finds in its own library or that are missing.</summary>
        private string? Resolve(string path, int line, ObjectId id)
        {
            if (path.Length == 0 || path.Contains("://", StringComparison.Ordinal) || path.Any(char.IsControl))
            {
                return null;
            }

            if (Path.IsPathRooted(path) || DriveLetter().IsMatch(path))
            {
                if (!blocks.FileExists(path))
                {
                    Report(FileReferenceCode, line, $"The file {path} is not on this computer.", warning: true, id);
                }

                return null;
            }

            if (_folder is null)
            {
                return null;
            }

            var full = Path.GetFullPath(Path.Combine(_folder, path.Replace('\\', Path.DirectorySeparatorChar)));
            if (!blocks.FileExists(full))
            {
                return null;
            }

            Report(FileReferenceCode, line, $"{path} is used from where it is: {full}", warning: false, id);
            return full;
        }

        private static string Quoted(string path) => path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;

        private void Report(string code, int? line, string message, bool warning, ObjectId id = default)
        {
            if (line is null && pins is not null)
            {
                message = $"{name}: {message}";
            }

            var item = warning ? Diagnostic.Warning(code, message) : Diagnostic.Info(code, message);
            if (line is { } number)
            {
                item = item.At(new SourceLocation(file is null ? null : Path.GetFileName(file), number, 1));
            }

            report.Add(id.IsEmpty ? item : item.For(id));
        }
    }

    [GeneratedRegex(@"\.(lib|sub|mod|model|inc|cir)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LibraryFile();

    [GeneratedRegex(@"^\s*(\.(?:lib|inc|include))\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IncludeLine();

    [GeneratedRegex(@"\b((?:wave)?file\s*=\s*)(""[^""]+""|[^\s"")]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileSetting();

    [GeneratedRegex(@"^\s*params\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParametersWord();

    /// <summary>What comes before the first <c>name=</c>; everything when there is none.</summary>
    [GeneratedRegex(@"^.*?(?=(?:(?<![\w.])[A-Za-z_]\w*\s*=)|$)", RegexOptions.CultureInvariant)]
    private static partial Regex BeforeAssignment();

    [GeneratedRegex(@"^[A-Za-z]:")]
    private static partial Regex DriveLetter();
}
