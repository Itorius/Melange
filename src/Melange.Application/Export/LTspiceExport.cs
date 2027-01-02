using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Formats.LTspice;
using Melange.Formats.LTspice.Schematics;
using Melange.Formats.LTspice.Symbols;
using Melange.IO;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Hierarchy;

namespace Melange.Application.Export;

/// <summary>One file of an LTspice export: its name, without a folder, and its text.</summary>
public sealed record LTspiceExportFile(string Name, string Text);

/// <summary>A project as LTspice files, not written yet.</summary>
/// <param name="Files">The schematic to open first, then the symbols and block schematics it uses, which belong next to it.</param>
/// <param name="Report">Warnings for what may simulate differently, infos for the rest.</param>
public sealed record LTspiceExportResult(IReadOnlyList<LTspiceExportFile> Files, IReadOnlyList<Diagnostic> Report)
{
    /// <summary>
    /// The files besides the schematic itself that are in <paramref name="folder"/> already with other contents. Whoever writes
    /// the export asks before replacing them: they may be someone's own.
    /// </summary>
    public IReadOnlyList<string> Conflicts(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return [.. Files.Skip(1)
            .Where(f => Path.Combine(folder, f.Name) is var path && File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(LTspiceText.Encode(f.Text)))
            .Select(f => f.Name)];
    }

    /// <summary>Writes the files to <paramref name="folder"/>, replacing those there.</summary>
    public void Write(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Directory.CreateDirectory(folder);

        // The schematic comes last: when a file fails, there is no schematic that lacks its parts.
        foreach (var file in Files.Reverse())
        {
            OutputFile.Write(Path.Combine(folder, file.Name), stream => stream.Write(LTspiceText.Encode(file.Text)));
        }
    }
}

/// <summary>
/// Makes LTspice files of a project (docs/architecture/07-file-formats.md, "Import and export"). Coordinates carry over 1:1.
/// LTspice's own parts keep their symbols; for the others, whose pins are elsewhere than those of LTspice's, a symbol file
/// is made. A sheet used as a block becomes a schematic with a symbol of its own. The active profile becomes directives
/// and the other analyses comments, as LTspice keeps those that are switched off.
/// </summary>
public static partial class LTspiceExport
{
    public const string SkippedCode = "export.skipped";
    public const string ValueCode = "export.value";
    public const string ToleranceCode = "export.tolerance";
    public const string RenamedCode = "export.renamed";
    public const string FileReferenceCode = "export.file-reference";
    public const string CharactersCode = "export.characters";
    public const string SheetsCode = "export.sheets";

    private const string LTspiceSource = "ltspice";
    private const int LineHeight = 32;

    /// <param name="project">The project.</param>
    /// <param name="catalog">Has the parts, and their symbols when it is an <see cref="ISymbolCatalog"/>.</param>
    /// <param name="dialect">The LTspice dialect, for the profile and names.</param>
    /// <param name="name">The name of the schematic, without extension; the other files' names start with it.</param>
    public static LTspiceExportResult Create(Project project, IComponentCatalog catalog, INetlistDialect dialect, string name)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        project = project with { Schematic = BusLabels.Add(project, catalog, dialect) };
        return new Run(project, BlockCatalog.For(catalog, project.Schematic), dialect, name).Export();
    }

    private sealed class Run(Project project, BlockCatalog catalog, INetlistDialect dialect, string name)
    {
        private readonly List<Diagnostic> _report = [];
        private readonly Dictionary<string, string> _symbols = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<LTspiceExportFile> _files = [];
        private readonly ConnectivityResult _connectivity = new NetExtractor(new CatalogPinResolver(catalog)).Extract(project.Schematic);
        private readonly HashSet<string> _toleranceParts = new(StringComparer.OrdinalIgnoreCase);

        private OneValueSweeps? _oneValueSweeps;

        public LTspiceExportResult Export()
        {
            var active = (project.ActiveProfile is { } chosen ? project.FindProfile(chosen) : null) ?? project.Profiles.FirstOrDefault();
            _oneValueSweeps = OneValueSweeps.Of(Elaborate(active));
            var document = _oneValueSweeps.Document;
            var hierarchy = SheetHierarchy.Of(project.Schematic);
            var sheets = hierarchy.TopSheets;

            // Several top sheets are one circuit in Melange; LTspice has one sheet, so they go below each other.
            var top = new SheetWriter(this, document.Elements, document.RawDirectives, l => NodeAtTop(document, l));
            var offset = GridPoint.Origin;
            foreach (var sheet in sheets)
            {
                top.Add(sheet, offset);
                offset = new GridPoint(0, (top.Bottom + 160) / 16 * 16);
            }

            if (sheets.Length > 1)
            {
                _report.Add(Diagnostic.Info(SheetsCode, $"The {sheets.Length} top sheets are on one sheet, below each other, because LTspice has only one."));
            }

            top.AddParameters();
            top.AddCouplings(document.Couplings);

            // The project's models, and directives about the whole simulation, which can be on a sheet used as a block.
            var topIds = sheets.Select(s => s.Id).ToHashSet();
            var moved = document.RawDirectives.Where(d => !topIds.Contains(d.Origin.Sheet)).Select(d => d.Text);
            if (!document.GlobalNodes.IsEmpty)
            {
                moved = moved.Prepend(".global " + string.Join(' ', document.GlobalNodes));
            }

            foreach (var text in moved.Concat(_oneValueSweeps.Lines))
            {
                top.AddBelow(text, isDirective: true);
            }

            foreach (var (target, value) in _oneValueSweeps.Values)
            {
                _report.Add(Diagnostic.Info(ValueCode, $"{target} is {value} in the schematic, the only value of its sweep in {active!.Name}, because LTspice refuses a sweep with one value."));
            }

            if (active is not null)
            {
                AddProfiles(top, active, document);
            }

            if (ModelTexts(document) is { Count: > 0 } models)
            {
                var file = name + "-models.lib";
                _files.Add(new LTspiceExportFile(file, string.Join("\n\n", models) + "\n"));
                top.AddBelow(Load(file), isDirective: true);
            }

            foreach (var path in document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).Select(e => e.Definition.ModelPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var file = Path.GetFileName(path);
                _files.Add(new LTspiceExportFile(file, LTspiceText.Decode(File.ReadAllBytes(path))));
                top.AddBelow(Load(file), isDirective: true);
            }

            static string Load(string file) => ".lib " + (file.Contains(' ', StringComparison.Ordinal) ? $"\"{file}\"" : file);

            NameUsedNets(top, document, topIds);

            foreach (var subcircuit in document.Subcircuits)
            {
                var sheet = project.Schematic.GetSheet(subcircuit.Sheet);
                var writer = new SheetWriter(this, subcircuit.Elements, subcircuit.RawDirectives, l => NodeInBlock(sheet, l));
                writer.Add(sheet, GridPoint.Origin);
                writer.AddParameters();
                writer.AddCouplings(subcircuit.Couplings);
                var file = BlockName(subcircuit.Sheet);
                _files.Add(new LTspiceExportFile(file + ".asc", AscWriter.Write(writer.ToSchematic())));
                _files.Add(new LTspiceExportFile(file + ".asy", AsyWriter.Write(BlockSymbol(subcircuit))));
            }

            if (_toleranceParts.Count > 0 || active?.Tolerance is not null)
            {
                _report.Add(Diagnostic.Info(ToleranceCode, "Tolerances and tolerance runs are not carried over; LTspice runs the nominal values."));
            }

            LTspiceExportFile[] files = [new(name + ".asc", AscWriter.Write(top.ToSchematic())), .. _files];
            var replaced = string.Concat(files.SelectMany(f => f.Text.EnumerateRunes()).Distinct().Select(r => r.ToString()).Where(c => LTspiceText.Encodable(c) != c && c != "μ"));
            if (replaced.Length > 0)
            {
                _report.Add(Diagnostic.Warning(CharactersCode, $"LTspice files cannot have these characters, which are spelled out or replaced by a question mark: {replaced}"));
            }

            return new LTspiceExportResult([.. files.Select(f => f with { Text = LTspiceText.Encodable(f.Text) })],
                [.. _report.DistinctBy(d => (d.Code, d.Message)).OrderByDescending(d => d.Severity)]);
        }

        private NetlistDocument Elaborate(SimulationProfile? profile) =>
            new Elaborator(catalog).Elaborate(project.Schematic, (profile ?? new SimulationProfile("None", new OperatingPoint())) with { Tolerance = null }, name, dialect).Document;

        /// <summary>The models that imported parts bring, which go in a file of their own.</summary>
        private static List<string> ModelTexts(NetlistDocument document) => [.. ModelReferences.Imported(document)];

        private void AddProfiles(SheetWriter top, SimulationProfile active, NetlistDocument document)
        {
            var lines = dialect.ProfileLines(document);
            foreach (var line in lines)
            {
                top.AddBelow(line, isDirective: true);
            }

            foreach (var other in project.Profiles.Where(p => !ReferenceEquals(p, active)))
            {
                // LTspice keeps an analysis that is switched off as a comment without its dot. What else the profile has is a second one.
                var its = dialect.ProfileLines(Elaborate(other));
                if (its.Count == 0)
                {
                    continue;
                }

                top.AddBelow(its[0].TrimStart('.'), isDirective: false);
                if (its.Skip(1).Except(lines).ToList() is { Count: > 0 } more)
                {
                    top.AddBelow($"With {other.Name}:\n" + string.Join('\n', more), isDirective: false);
                }
            }
        }

        /// <summary>
        /// A net without a label has a number for a name, and LTspice counts differently. Those that a directive or the profile
        /// mentions get a label, so that the name stays right.
        /// </summary>
        private void NameUsedNets(SheetWriter top, NetlistDocument document, HashSet<ObjectId> topIds)
        {
            var words = top.Directives.SelectMany(t => Word().Matches(t)).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var net in _connectivity.Nets.Where(n => n.NameSource == NetNameSource.Auto && n.Sheet is { } sheet && topIds.Contains(sheet)))
            {
                if (document.SourceMap.NodeOf(BlockPath.Root, net.Key)?.Node is { } node && words.Contains(node))
                {
                    top.AddLabel(net, node);
                }
            }
        }

        /// <summary>
        /// The node of a label on a top sheet: the one name of its net. A second label on it is given the same, because on
        /// another sheet, which goes on the same one in LTspice, it could be the name of something else.
        /// </summary>
        private string NodeAtTop(NetlistDocument document, (ObjectId Id, string Name) label) =>
            _connectivity.BusOf(label.Id) is { } bus ? OfBus(label, bus, net => document.SourceMap.NodeOf(BlockPath.Root, net.Key)?.Node ?? net.Name)
            : _connectivity.NetsOf(label.Id).FirstOrDefault() is { } net && document.SourceMap.NodeOf(BlockPath.Root, net.Key) is { } node
                ? Renamed(label, node.Node)
                : Legal(label);

        /// <summary>The node of a label or port on a sheet used as a block. A port has the name of the block's pin, and so does the rest of its net.</summary>
        private string NodeInBlock(Sheet sheet, (ObjectId Id, string Name) label)
        {
            if (_connectivity.BusOf(label.Id) is { } bus)
            {
                return sheet.Find(label.Id) is Port ? label.Name : OfBus(label, bus, net => Legal(PortAt(sheet, net)?.Name ?? net.Name));
            }

            if (sheet.Find(label.Id) is Port || _connectivity.NetsOf(label.Id).FirstOrDefault() is not { } net)
            {
                return Legal(label);
            }

            var port = PortAt(sheet, net);
            if (port is not null && net.IsGlobal)
            {
                _report.Add(Diagnostic.Warning(ValueCode, $"The port {port.Value.Name} is also the global net {net.Name}. LTspice may keep only one of these connections.").For(port.Value.Id));
                return Legal(label);
            }

            return Renamed(label, Legal((label.Id, port?.Name ?? net.Name)));
        }

        /// <summary>The port on a net, with the name of the net of its bus when it is one.</summary>
        private (ObjectId Id, string Name)? PortAt(Sheet sheet, Net net) => sheet.Ports.FirstOrDefault(p => net.Objects.Contains(p.Id)) is not { } port ? null
            : _connectivity.BusOf(port.Id) is { } bus && BusName.TryParse(port.Name, out var name) && bus.Nets.IndexOf(net) is >= 0 and var place ? (port.Id, name.Nets.ElementAt(place))
            : (port.Id, port.Name);

        /// <summary>The label of a bus whose nets have these nodes. LTspice has no way to write one whose nets are not numbered in a row.</summary>
        private string OfBus((ObjectId Id, string Name) label, Bus bus, Func<Net, string> nodeOf)
        {
            var nodes = bus.Nets.Select(nodeOf).ToList();
            if (BusName.Of(nodes) is { } whole)
            {
                return Renamed(label, whole.ToString());
            }

            var others = BusName.TryParse(label.Name, out var own) ? nodes.Except(own.Nets, StringComparer.OrdinalIgnoreCase).ToList() : nodes;
            _report.Add(Diagnostic.Warning(ValueCode, $"The bus {label.Name} is joined to nets with other names ({string.Join(", ", others)}), and LTspice keeps them apart. Give them the same names.").For(label.Id));
            return label.Name;
        }

        private string Legal(string name) => dialect.IsNodeName(name) ? name : SpiceNames.Sanitize(name);

        private string Legal((ObjectId Id, string Name) label) => Renamed(label, Legal(label.Name));

        private string Renamed((ObjectId Id, string Name) label, string to)
        {
            if (!string.Equals(label.Name, to, StringComparison.OrdinalIgnoreCase))
            {
                _report.Add(Diagnostic.Info(RenamedCode, $"The net {label.Name} is called {to} in LTspice.").For(label.Id));
            }

            return to;
        }

        private string BlockName(ObjectId sheet) => $"{name}-{catalog.SubcircuitName(sheet)}";

        /// <summary>A part as an LTspice symbol instance; null when it cannot be one, which is reported.</summary>
        public AscSymbol? Symbol(ComponentInstance component, IReadOnlyDictionary<ObjectId, NetlistElement> elements, GridPoint offset)
        {
            var found = catalog.Find(component.Definition.ToString());
            var definition = found?.For(component.Properties) ?? found;
            var isBlock = component.Definition.SheetId is not null;
            var isLTspice = component.Definition.Source.Equals(LTspiceSource, StringComparison.OrdinalIgnoreCase);
            if ((definition is null && !isLTspice) || (isBlock && !elements.ContainsKey(component.Id)))
            {
                _report.Add(Diagnostic.Warning(SkippedCode, $"{component.Designator} is left out: {(isBlock ? "its sheet is missing or contains itself" : $"{component.Definition} is not in any library")}.").For(component.Id));
                return null;
            }

            if (definition is not null && LogicElements.IsConverter(definition))
            {
                _report.Add(Diagnostic.Warning(SkippedCode, $"{component.Designator} is left out: LTspice has no converter between a voltage and a number on a bus.").For(component.Id));
                return null;
            }

            if (definition?.Code is not null)
            {
                _report.Add(Diagnostic.Warning(SkippedCode, $"{component.Designator} is left out: LTspice cannot run a code block.").For(component.Id));
                return null;
            }

            if (definition is not null && LogicElements.IsLogic(definition))
            {
                _report.Add(Diagnostic.Warning(SkippedCode, $"{component.Designator} is left out: logic parts cannot be exported yet. LTspice has gates and flip-flops of its own, under Digital.").For(component.Id));
                return null;
            }

            if (definition is not null && FunctionBlocks.IsBlock(definition))
            {
                _report.Add(Diagnostic.Warning(SkippedCode, $"{component.Designator} is left out: LTspice has no symbol for a function block. In a netlist for LTspice it is a source with a formula.").For(component.Id));
                return null;
            }

            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["InstName"] = elements.TryGetValue(component.Id, out var element) ? element.Name : definition?.ElementName(component.Designator) ?? component.Designator,
            };
            string symbol;
            if (isBlock)
            {
                symbol = BlockName(component.Definition.SheetId!.Value);
                if (component.Properties.Count > 0)
                {
                    // The line replaces the symbol's, so it has every parameter.
                    attributes["SpiceLine"] = Assignments(definition!, component.Properties);
                }
            }
            else if (isLTspice)
            {
                symbol = component.Definition.Name.Replace('/', '\\');
                OwnFields(component, definition, attributes);
            }
            else
            {
                symbol = MadeSymbol(definition!);
                PrintedFields(component, definition!, attributes);
            }

            return new AscSymbol(0, symbol, component.Position + offset, component.Orientation.ToString(), attributes, []);
        }

        private static string Assignments(ComponentDefinition block, IReadOnlyDictionary<string, string> values) =>
            string.Join(' ', block.Parameters.Select(p =>
                $"{p.Name}={(values.TryGetValue(p.Name, out var own) && !string.IsNullOrWhiteSpace(own) ? block.SpiceText(p.Name, own) : p.Inherited)}"));

        /// <summary>The values of one of LTspice's own parts, whose parameters are LTspice's fields.</summary>
        private void OwnFields(ComponentInstance component, ComponentDefinition? definition, Dictionary<string, string> attributes)
        {
            foreach (var (parameter, value) in component.Properties.Where(p => !string.IsNullOrWhiteSpace(p.Value)))
            {
                var attribute = parameter.ToLowerInvariant() switch
                {
                    "value" => "Value",
                    "value2" => "Value2",
                    "spiceline" => "SpiceLine",
                    "spiceline2" => "SpiceLine2",
                    "spicemodel" => "SpiceModel",
                    ComponentDefinition.PrefixProperty => "Prefix",

                    // Some symbols name their file in SpiceModel (LTspiceSymbolMapper).
                    ComponentDefinition.ModelFileParameter => definition is not null && definition.FindParameter("spiceline") is null ? "SpiceModel" : "ModelFile",
                    _ => null,
                };
                if (attribute is null)
                {
                    _report.Add(Diagnostic.Warning(ValueCode, $"{component.Designator}: {parameter} ({value}) is not carried over.").For(component.Id));
                    continue;
                }

                attributes[attribute] = definition?.SpiceText(parameter, value) ?? value.Trim();
            }

            // As a line, whose first three words are the name and the nodes.
            const string Start = "V + - ";
            if (_oneValueSweeps?.Apply(component.Id, Start + attributes.GetValueOrDefault("Value")) is { } line && line != Start + attributes.GetValueOrDefault("Value"))
            {
                attributes["Value"] = line[Start.Length..];
            }

            foreach (var text in attributes.Values)
            {
                ReportFiles(text, component.Id);
            }
        }

        /// <summary>
        /// The values of a part with a symbol made here. LTspice prints the name, the nodes, Value and Value2, so they get
        /// what the part's netlist line has after its nodes.
        /// </summary>
        private void PrintedFields(ComponentInstance component, ComponentDefinition definition, Dictionary<string, string> attributes)
        {
            if (definition.FindParameter("tol") is not null && component.Properties.ContainsKey("tol"))
            {
                _toleranceParts.Add(component.Designator);
            }

            // Stands for a node, and is no value.
            const string Node = "\u00A7";
            var nodes = Enumerable.Repeat(Node, definition.Pins.Length).ToList();
            var line = definition.Render(component.Id, attributes["InstName"], nodes, component.Properties, dialect.Id);
            if (line.Text is null)
            {
                foreach (var problem in line.Diagnostics.Where(d => d.IsError))
                {
                    _report.Add(Diagnostic.Warning(ValueCode, problem.Message).For(component.Id));
                }

                return;
            }

            // LTspice's resistors have no parasitics; in a netlist they are parts of their own.
            var written = definition.TemplateFor(dialect.Id).Names;
            foreach (var parameter in definition.Parameters.Where(p => p.IsWritten && !written.Contains(p.Name)))
            {
                if (component.Properties.TryGetValue(parameter.Name, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    _report.Add(Diagnostic.Warning(ValueCode, $"{component.Designator}: {parameter.NameInText} ({value}) is not carried over.").For(component.Id));
                }
            }

            var words = (_oneValueSweeps?.Apply(component.Id, line.Text) ?? line.Text).Split(' ');
            var printed = string.Join(' ', words.Skip(1).SkipWhile(w => w == Node)).Trim();
            if (printed.Contains(Node, StringComparison.Ordinal))
            {
                _report.Add(Diagnostic.Warning(ValueCode, $"{component.Designator}: LTspice has no symbol that names a node among its values, so they are left out.").For(component.Id));
                return;
            }

            var end = EndOfWord(printed);
            Set("Value", printed[..end]);
            Set("Value2", printed[end..].Trim());
            ReportFiles(printed, component.Id);

            void Set(string attribute, string text)
            {
                if (text.Length > 0)
                {
                    attributes[attribute] = text;
                }
            }
        }

        public void ReportFiles(string text, ObjectId id)
        {
            foreach (Match match in FullPath().Matches(text))
            {
                _report.Add(Diagnostic.Info(FileReferenceCode, $"{match.Value.Trim('"')} is used from where it is; another computer needs a copy.").For(id));
            }
        }

        /// <summary>The first word, where an expression in braces or a function with its arguments is one word.</summary>
        private static int EndOfWord(string text)
        {
            var depth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                depth += text[i] switch { '{' or '(' => 1, '}' or ')' => -1, _ => 0 };
                if (depth <= 0 && text[i] == ' ')
                {
                    return i;
                }
            }

            return text.Length;
        }

        /// <summary>The name of the symbol file made for a part that is not LTspice's; it is made once.</summary>
        private string MadeSymbol(ComponentDefinition definition)
        {
            if (!_symbols.TryGetValue(definition.Reference, out var file))
            {
                var source = definition.Source.Equals("melange-basic", StringComparison.OrdinalIgnoreCase) ? "melange" : SpiceNames.Sanitize(definition.Source);
                _symbols[definition.Reference] = file = $"{source}-{SpiceNames.Sanitize(definition.Name)}";
                var symbol = AsyDrawing.Of(definition, catalog.FindSymbol(definition.Reference), "CELL", new Dictionary<string, string>
                {
                    ["Prefix"] = Prefix(definition),
                    ["Description"] = definition.Description,
                });
                _files.Add(new LTspiceExportFile(file + ".asy", AsyWriter.Write(symbol)));
            }

            return file;
        }

        // The two-letter prefixes of LTspice's own transistors tell the polarity, and give a MOSFET without a body pin one.
        private static string Prefix(ComponentDefinition definition) =>
            (definition.ModelParameter is { } model ? definition.FindParameter(model)?.Default : null) switch
            {
                "NPN" => "QN",
                "PNP" => "QP",
                "NMOS" => "MN",
                "PMOS" => "MP",
                _ => definition.SpicePrefix,
            };

        /// <summary>A symbol of type BLOCK without a prefix stands for the schematic with its name.</summary>
        private AsySymbol BlockSymbol(NetlistSubcircuit subcircuit)
        {
            var reference = ComponentRef.ForSheet(subcircuit.Sheet).ToString();
            var definition = catalog.Find(reference)!;
            var attributes = new Dictionary<string, string>();
            if (!definition.Parameters.IsEmpty)
            {
                attributes["SpiceLine"] = Assignments(definition, PropertyBag.Empty);
            }

            // The pins have the names of the ports, which are nets of the schematic.
            var symbol = AsyDrawing.Of(definition, catalog.FindSymbol(reference), "BLOCK", attributes);
            return symbol with
            {
                Pins = [.. symbol.Pins.Select(pin => pin.Name is { } net && !BusName.TryParse(net, out _) ? pin with { Attributes = new Dictionary<string, string>(pin.Attributes) { ["PinName"] = Legal(net) } } : pin)],
            };
        }

        /// <summary>The place of a pin of a part on a sheet.</summary>
        public GridPoint? PinPosition(ComponentInstance component, int pin) =>
            catalog.Find(component.Definition.ToString())?.For(component.Properties) is { } definition && pin < definition.Pins.Length
                ? component.Orientation.Apply(definition.Pins[pin].Position) + component.Position
                : null;

        public bool IsGround(ComponentInstance component) =>
            catalog.Find(component.Definition.ToString())?.Kind == ComponentKind.Ground;
    }

    /// <summary>Collects one <c>.asc</c>.</summary>
    private sealed class SheetWriter(Run run, ImmutableArray<NetlistElement> elements, ImmutableArray<RawDirective> directives, Func<(ObjectId Id, string Name), string> nodeOf)
    {
        private static readonly AsyAlignment Left = new("Left");

        private readonly Dictionary<ObjectId, NetlistElement> _elements = elements.ToDictionary(e => e.Origin.Object);
        private readonly ILookup<ObjectId, RawDirective> _directives = directives.ToLookup(d => d.Origin.Object);
        private readonly Dictionary<ObjectId, (SheetObject Object, GridPoint Offset)> _placed = [];
        private readonly ImmutableArray<AscWire>.Builder _wires = ImmutableArray.CreateBuilder<AscWire>();
        private readonly ImmutableArray<AscFlag>.Builder _flags = ImmutableArray.CreateBuilder<AscFlag>();
        private readonly ImmutableArray<AscSymbol>.Builder _parts = ImmutableArray.CreateBuilder<AscSymbol>();
        private readonly ImmutableArray<AscText>.Builder _texts = ImmutableArray.CreateBuilder<AscText>();
        private readonly ImmutableArray<AscBusTap>.Builder _taps = ImmutableArray.CreateBuilder<AscBusTap>();
        private readonly List<Sheet> _sheets = [];
        private GridRect? _bounds;
        private int? _nextLine;

        /// <summary>The lowest point used so far.</summary>
        public int Bottom => Math.Max(_bounds?.Max.Y ?? 0, _nextLine ?? int.MinValue);

        /// <summary>The directives so far.</summary>
        public IEnumerable<string> Directives => _texts.Where(t => t.IsDirective).Select(t => t.Text);

        public void Add(Sheet sheet, GridPoint offset)
        {
            _sheets.Add(sheet);

            // The offset is where the sheet's top goes, so that it is clear of the one above.
            var points = sheet.Objects.Values.SelectMany(Points).ToList();
            if (offset != GridPoint.Origin && points.Count > 0)
            {
                offset -= new GridPoint(0, points.Min(p => p.Y) / 16 * 16);
            }

            _taps.AddRange(sheet.Taps.Select(t => new AscBusTap(t.BusEnd + offset, t.NetEnd + offset)));
            foreach (var item in sheet.Objects.Values)
            {
                _placed[item.Id] = (item, offset);
                foreach (var point in Points(item))
                {
                    Include(point + offset);
                }

                switch (item)
                {
                    case Wire wire:
                        _wires.Add(new AscWire(wire.A + offset, wire.B + offset));
                        break;
                    case ComponentInstance part when run.IsGround(part):
                        _flags.Add(new AscFlag(run.PinPosition(part, 0)!.Value + offset, "0"));
                        break;
                    case ComponentInstance part:
                        if (run.Symbol(part, _elements, offset) is { } symbol)
                        {
                            _parts.Add(symbol);
                        }

                        break;
                    case NetLabel label:
                        _flags.Add(Flag(label.Id, label.Name, label.Anchor + offset, null));
                        break;
                    case Port port:
                        _flags.Add(Flag(port.Id, port.Name, port.Anchor + offset, port.Direction switch
                        {
                            PortDirection.Input => "In",
                            PortDirection.Output => "Out",
                            _ => "BiDir",
                        }));
                        break;
                    case TextItem text:
                        AddText(text.Anchor + offset, text.Text, isDirective: false);
                        break;
                    case Directive directive:
                        foreach (var kept in _directives[directive.Id])
                        {
                            AddText(directive.Anchor + offset, kept.Text, isDirective: true);
                            run.ReportFiles(kept.Text, directive.Id);
                        }

                        break;
                }
            }
        }

        /// <summary>
        /// Adds the parameters of the sheets as one text, because LTspice has them on the schematic. Those that a block's symbol
        /// has are not among the directives.
        /// </summary>
        public void AddParameters()
        {
            var lines = _sheets.SelectMany(s => s.Parameters.Select(p => p.IdOn(s.Id))).SelectMany(id => _directives[id]).Select(d => d.Text).ToList();
            if (lines.Count > 0)
            {
                AddBelow(string.Join('\n', lines), isDirective: true);
            }
        }

        /// <summary>Adds the couplings between inductors, which LTspice has on the schematic too.</summary>
        public void AddCouplings(ImmutableArray<NetlistCoupling> couplings)
        {
            if (!couplings.IsEmpty)
            {
                AddBelow(string.Join('\n', couplings.Select(c => c.ToSpice())), isDirective: true);
            }
        }

        /// <summary>Adds a text under everything else.</summary>
        public void AddBelow(string text, bool isDirective)
        {
            _nextLine ??= ((_bounds?.Max.Y ?? 0) + 96) / 16 * 16;
            AddText(new GridPoint(_bounds?.Min.X ?? 0, _nextLine.Value), text, isDirective);
            _nextLine += LineHeight * text.Split('\n').Length;
        }

        public void AddLabel(Net net, string name)
        {
            var place = net.Objects.Select(o => _placed.GetValueOrDefault(o)).Where(o => o.Object is Wire).Select(o => (GridPoint?)(((Wire)o.Object).A + o.Offset)).FirstOrDefault()
                ?? net.Pins.Select(p => _placed.GetValueOrDefault(p.Component) is { Object: ComponentInstance part } placed ? run.PinPosition(part, p.Index) + placed.Offset : null).FirstOrDefault(p => p is not null);
            if (place is { } at)
            {
                _flags.Add(new AscFlag(at, name));
            }
        }

        public AscSchematic ToSchematic() =>
            new(_wires.ToImmutable(), _flags.ToImmutable(), _parts.ToImmutable(), _texts.ToImmutable(), [], [], []) { BusTaps = _taps.ToImmutable() };

        private AscFlag Flag(ObjectId id, string name, GridPoint at, string? port) =>
            NetExtractor.IsGroundName(name) ? new AscFlag(at, "0") : new AscFlag(at, nodeOf((id, name)), port);

        private void AddText(GridPoint at, string text, bool isDirective) => _texts.Add(new AscText(0, at, Left, 2, isDirective, text));

        private void Include(GridPoint point) =>
            _bounds = _bounds is { } bounds ? bounds.Union(new GridRect(point, point)) : new GridRect(point, point);

        private IEnumerable<GridPoint> Points(SheetObject item) => item switch
        {
            Wire wire => [wire.A, wire.B],
            ComponentInstance part => Enumerable.Range(0, int.MaxValue).Select(i => run.PinPosition(part, i)).TakeWhile(p => p is not null).Select(p => p!.Value).Prepend(part.Position),
            NetLabel label => [label.Anchor],
            Port port => [port.Anchor],
            BusTap tap => [tap.BusEnd, tap.NetEnd],
            TextItem text => [text.Anchor, text.Anchor + new GridPoint(0, LineHeight * text.Text.Count(c => c == '\n'))],
            Directive directive => [directive.Anchor, directive.Anchor + new GridPoint(0, LineHeight * directive.Text.Count(c => c == '\n'))],
            _ => [],
        };
    }

    [GeneratedRegex(@"[A-Za-z_]\w*", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex("\"(?:[A-Za-z]:[\\\\/]|\\\\\\\\|/)[^\"]+\"|(?<![\\w\"/*.)}])(?:[A-Za-z]:[\\\\/]|\\\\\\\\)[^\\s\"]+", RegexOptions.CultureInvariant)]
    private static partial Regex FullPath();
}
