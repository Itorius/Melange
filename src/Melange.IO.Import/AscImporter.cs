using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Schematics;
using Melange.Library;
using Melange.Schematic;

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
/// grounds, labels and ports; analyses become profiles and other directives stay on the sheet as written.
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

    /// <summary>The library source of LTspice's own symbols.</summary>
    public const string LTspiceSource = "ltspice";

    private static readonly ComponentRef Ground = new("melange-basic", "ground");

    /// <param name="asc">The schematic as read.</param>
    /// <param name="name">The project's name.</param>
    /// <param name="catalog">Knows the parts of the LTspice library, to check and split values; parts it lacks are imported and reported.</param>
    /// <param name="file">The <c>.asc</c> file, for the report and for files the schematic names relative to itself; null when there is none.</param>
    /// <param name="fileExists">Replaces <see cref="File.Exists(string)"/> (for tests).</param>
    public static ImportResult Import(AscSchematic asc, string name, IComponentCatalog catalog, string? file = null, Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(asc);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(catalog);
        return new Run(asc, name, catalog, file, fileExists ?? File.Exists).Import();
    }

    private sealed class Run(AscSchematic asc, string name, IComponentCatalog catalog, string? file, Func<string, bool> fileExists)
    {
        private readonly List<Diagnostic> _report = [];
        private readonly List<SheetObject> _objects = [];
        private readonly string? _folder = file is null ? null : Path.GetDirectoryName(Path.GetFullPath(file));

        public ImportResult Import()
        {
            // A bus can have dozens of taps; one line says it.
            var taps = asc.Skipped.Count(s => s.Reason == AscReader.BusTapReason);
            if (taps > 0)
            {
                Report(BusCode, null, $"{taps.ToString(CultureInfo.InvariantCulture)} bus {(taps == 1 ? "tap was" : "taps were")} left out; nets with the same label are still connected.", warning: true);
            }

            foreach (var skipped in asc.Skipped.Where(s => s.Reason != AscReader.BusTapReason))
            {
                Report(UnreadableLineCode, skipped.Line, $"Skipped, {skipped.Reason}: {skipped.Text}", warning: true);
            }

            _objects.AddRange(asc.Wires.Where(w => w.A != w.B).Select(w => new Wire(ObjectId.NewId(), w.A, w.B)));
            Flags();
            Symbols();
            var profiles = Texts();
            Appearance();

            var project = new Project(name)
            {
                Schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), name).With(_objects)),
                Profiles = profiles,
                PreferredSimulator = LTspiceSource,
            };
            return new ImportResult(project, [.. _report.OrderByDescending(d => d.Severity)]);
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
                if (BusName().IsMatch(flag.Name))
                {
                    _report.Add(Diagnostic.Warning(BusCode, $"{flag.Name} names a bus, which Melange does not have; it is an ordinary net here.").For(item.Id));
                }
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
                var definition = catalog.Find(reference.ToString());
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

                var properties = Properties(symbol, designator, definition, id);
                _objects.Add(new ComponentInstance(id, reference, designator, symbol.Position, orientation, properties));
                if (definition is null)
                {
                    var own = _folder is not null && fileExists(Path.Combine(_folder, symbol.Name.Replace('\\', Path.DirectorySeparatorChar) + ".asy"));
                    Report(UnknownSymbolCode, symbol.Line, own
                        ? $"{designator} uses the symbol file {symbol.Name}.asy next to the schematic, which Melange cannot use yet."
                        : $"{designator} uses the symbol {symbol.Name}, which is not in the LTspice library on this computer.", warning: true, id);
                }
                else
                {
                    // What the netlist would say about the values, while it is clear where they come from.
                    var nodes = Enumerable.Repeat("0", definition.Pins.Length).ToList();
                    foreach (var problem in definition.Render(id, definition.SpicePrefix + "1", nodes, properties).Diagnostics.Where(d => d.IsError && d.Code != LibraryCodes.MissingParameter))
                    {
                        Report(ValueCode, symbol.Line, $"{designator}: {problem.Message[(problem.Message.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim()}", warning: true, id);
                    }
                }
            }
        }

        private PropertyBag Properties(AscSymbol symbol, string designator, ComponentDefinition? definition, ObjectId id)
        {
            var kind = definition?.FindParameter("value")?.Kind ?? ParameterKind.Text;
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
                    case "SPICEMODEL" when !LibraryFile().IsMatch(text):
                        values["spicemodel"] = text;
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
            if (values.Remove("spicemodel", out var model))
            {
                values["value"] = values.TryGetValue("value", out var after) ? $"{model} {after}" : model;
            }

            if (values.TryGetValue("value", out var value))
            {
                var (first, rest) = SpiceValues.Split(kind, value);
                values["value"] = first;
                if (rest.Length > 0)
                {
                    values["value2"] = values.TryGetValue("value2", out var second) ? $"{rest} {second}" : rest;
                }
            }

            return PropertyBag.Create(values.Where(v => v.Value.Length > 0));
        }

        private ImmutableList<Analysis.SimulationProfile> Texts()
        {
            var directives = new AscDirectives(asc.Texts.Where(t => t.IsDirective).Select(t => (t.Line, t.Text)),
                (code, line, message, warning) => Report(code, line, message, warning));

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

            if (profiles.IsEmpty)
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
                if (!fileExists(path))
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
            if (!fileExists(full))
            {
                return null;
            }

            Report(FileReferenceCode, line, $"{path} is used from where it is: {full}", warning: false, id);
            return full;
        }

        private static string Quoted(string path) => path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;

        private void Report(string code, int? line, string message, bool warning, ObjectId id = default)
        {
            var item = warning ? Diagnostic.Warning(code, message) : Diagnostic.Info(code, message);
            if (line is { } number)
            {
                item = item.At(new SourceLocation(file is null ? null : Path.GetFileName(file), number, 1));
            }

            _report.Add(id.IsEmpty ? item : item.For(id));
        }
    }

    [GeneratedRegex(@"\[\s*\d+\s*:\s*\d+\s*\]")]
    private static partial Regex BusName();

    [GeneratedRegex(@"\.(lib|sub|mod|model|inc|cir)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LibraryFile();

    [GeneratedRegex(@"^\s*(\.(?:lib|inc|include))\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IncludeLine();

    [GeneratedRegex(@"\b((?:wave)?file\s*=\s*)(""[^""]+""|[^\s"")]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileSetting();

    [GeneratedRegex(@"^[A-Za-z]:")]
    private static partial Regex DriveLetter();
}
