using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;

namespace Melange.Library.Symbols;

/// <summary>The result of reading a symbol file: the symbol, or null when it could not be read, and the problems found.</summary>
public sealed record SymbolReadResult(SymbolDefinition? Symbol, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// Reads and writes <c>.msym</c> files (docs/architecture/07-file-formats.md): a JSON object with
/// the symbol's name, pins and graphics. Output is deterministic, with one pin or primitive per
/// line so that diffs stay readable, and reading then writing a file written here gives the
/// same bytes. Reading never throws for a bad file; it reports diagnostics instead.
/// </summary>
/// <example>
/// <code>
/// {
///   "format": "melange.symbol",
///   "version": 1,
///   "name": "resistor",
///   "description": "Resistor",
///   "pins": [
///     {"name":"1","position":[0,0]},
///     {"name":"2","position":[0,64]}
///   ],
///   "graphics": [
///     {"type":"line","a":[0,0],"b":[0,16]}
///   ]
/// }
/// </code>
/// </example>
public static class SymbolFile
{
    public const string Format = "melange.symbol";
    public const int Version = 1;
    public const string Extension = ".msym";

    private static readonly JsonWriterOptions CompactOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Dictionary<string, LineStyle> Styles = new()
    {
        ["solid"] = LineStyle.Solid,
        ["dash"] = LineStyle.Dash,
        ["dot"] = LineStyle.Dot,
        ["dash-dot"] = LineStyle.DashDot,
        ["dash-dot-dot"] = LineStyle.DashDotDot,
    };

    private static readonly Dictionary<string, TextAlignment> Alignments = new()
    {
        ["left"] = TextAlignment.Left,
        ["center"] = TextAlignment.Center,
        ["right"] = TextAlignment.Right,
        ["top"] = TextAlignment.Top,
        ["bottom"] = TextAlignment.Bottom,
    };

    public static string Write(SymbolDefinition symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);

        var text = new StringBuilder();
        text.Append("{\n");
        text.Append(CultureInfo.InvariantCulture, $"  \"format\": {Encode(Format)},\n");
        text.Append(CultureInfo.InvariantCulture, $"  \"version\": {Version},\n");
        text.Append(CultureInfo.InvariantCulture, $"  \"name\": {Encode(symbol.Name)},\n");
        if (symbol.Description.Length > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"  \"description\": {Encode(symbol.Description)},\n");
        }

        AppendArray(text, "pins", symbol.Pins.Select(p => Compact(w => WritePin(w, p))), last: false);
        AppendArray(text, "graphics", symbol.Graphics.Select(g => Compact(w => WritePrimitive(w, g))), last: true);
        text.Append("}\n");
        return text.ToString();
    }

    /// <summary>Reads a symbol of library <paramref name="source"/>; <paramref name="file"/> is used in diagnostics.</summary>
    public static SymbolReadResult Read(string text, string source, string? file = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var diagnostics = new DiagnosticCollector();
        try
        {
            var symbol = ReadSymbol(text, source, file, diagnostics);
            return new SymbolReadResult(symbol, diagnostics.ToList());
        }
        catch (SymbolFormatException e)
        {
            diagnostics.Add(Error(file, e.Path, e.Message));
            return new SymbolReadResult(null, diagnostics.ToList());
        }
    }

    private static SymbolDefinition ReadSymbol(string text, string source, string? file, DiagnosticCollector diagnostics)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false }) as JsonObject
                ?? throw new SymbolFormatException("The file must contain a JSON object.", "$");
        }
        catch (JsonException e)
        {
            throw new SymbolFormatException($"The file is not valid JSON: {e.Message}", "$");
        }

        var format = RequireString(root, "format", "$");
        if (format != Format)
        {
            throw new SymbolFormatException($"Expected a '{Format}' file but this is '{format}'.", "$.format");
        }

        var version = RequireInt(root, "version", "$");
        if (version < 1)
        {
            throw new SymbolFormatException($"Version {version} is not valid.", "$.version");
        }

        if (version > Version)
        {
            diagnostics.Add(Located(Diagnostic.Warning(SymbolCodes.NewerVersion, $"The symbol was saved by a newer version of Melange (format version {version}); parts of it may be missing."), file));
        }

        var name = RequireString(root, "name", "$");
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new SymbolFormatException("'name' must not be empty.", "$.name");
        }

        var description = OptionalString(root, "description", "$") ?? "";

        var pins = ImmutableArray.CreateBuilder<SymbolPin>();
        var pinNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, path) in Objects(root, "pins", "$"))
        {
            var pin = new SymbolPin(RequireString(item, "name", path), RequirePoint(item, "position", path), OptionalString(item, "number", path));
            if (string.IsNullOrWhiteSpace(pin.Name))
            {
                throw new SymbolFormatException("A pin name must not be empty.", path + ".name");
            }

            if (!pinNames.Add(pin.Name))
            {
                throw new SymbolFormatException($"There are two pins named '{pin.Name}' (pin names ignore case).", path + ".name");
            }

            pins.Add(pin);
        }

        var graphics = ImmutableArray.CreateBuilder<SymbolPrimitive>();
        foreach (var (item, path) in Objects(root, "graphics", "$"))
        {
            var primitive = ReadPrimitive(item, path);
            if (primitive is null)
            {
                var type = OptionalString(item, "type", path);
                diagnostics.Add(Located(Diagnostic.Warning(SymbolCodes.UnknownPrimitive, $"{name}: '{type}' at {path} is not a known graphic and is skipped."), file));
                continue;
            }

            graphics.Add(primitive);
        }

        return new SymbolDefinition(source, name, pins.ToImmutable(), graphics.ToImmutable()) { Description = description };
    }

    private static SymbolPrimitive? ReadPrimitive(JsonObject item, string path)
    {
        var type = RequireString(item, "type", path);
        return type switch
        {
            "line" => new SymbolLine(RequirePoint(item, "a", path), RequirePoint(item, "b", path), ReadStyle(item, path)),
            "rect" => new SymbolRect(RequirePoint(item, "a", path), RequirePoint(item, "b", path), OptionalBool(item, "filled", path), ReadStyle(item, path)),
            "ellipse" => new SymbolEllipse(RequirePoint(item, "a", path), RequirePoint(item, "b", path), OptionalBool(item, "filled", path), ReadStyle(item, path)),
            "arc" => new SymbolArc(RequirePoint(item, "a", path), RequirePoint(item, "b", path), RequirePoint(item, "start", path), RequirePoint(item, "end", path), ReadStyle(item, path)),
            "polygon" => ReadPolygon(item, path),
            "text" => new SymbolText(RequirePoint(item, "anchor", path), RequireString(item, "text", path), ReadAlignment(item, path), OptionalBool(item, "vertical", path), ReadSize(item, path), OptionalBool(item, "overline", path)),
            "field" => new SymbolField(RequirePoint(item, "anchor", path), RequireString(item, "field", path), ReadAlignment(item, path), OptionalBool(item, "vertical", path), ReadSize(item, path)),
            _ => null,
        };
    }

    private static SymbolPolygon ReadPolygon(JsonObject item, string path)
    {
        if (item["points"] is not JsonArray array)
        {
            throw new SymbolFormatException("'points' must be an array of [x, y].", path + ".points");
        }

        var points = ImmutableArray.CreateBuilder<GridPoint>(array.Count);
        for (var i = 0; i < array.Count; i++)
        {
            points.Add(ToPoint(array[i]) ?? throw new SymbolFormatException("Each point must be [x, y] with whole numbers.", string.Create(CultureInfo.InvariantCulture, $"{path}.points[{i}]")));
        }

        var closed = OptionalBool(item, "closed", path);
        var filled = OptionalBool(item, "filled", path);
        if (points.Count < 2)
        {
            throw new SymbolFormatException("A polygon needs at least two points.", path + ".points");
        }

        if (filled && !closed)
        {
            throw new SymbolFormatException("Only a closed polygon can be filled.", path + ".filled");
        }

        return new SymbolPolygon(points.ToImmutable(), closed, filled, ReadStyle(item, path));
    }

    private static LineStyle ReadStyle(JsonObject item, string path) =>
        OptionalString(item, "style", path) is { } style
            ? Styles.TryGetValue(style, out var value) ? value : throw new SymbolFormatException($"'{style}' is not one of {string.Join(", ", Styles.Keys)}.", path + ".style")
            : LineStyle.Solid;

    private static TextAlignment ReadAlignment(JsonObject item, string path) =>
        OptionalString(item, "align", path) is { } align
            ? Alignments.TryGetValue(align, out var value) ? value : throw new SymbolFormatException($"'{align}' is not one of {string.Join(", ", Alignments.Keys)}.", path + ".align")
            : TextAlignment.Left;

    private static int ReadSize(JsonObject item, string path)
    {
        if (item["size"] is null)
        {
            return SymbolText.DefaultSize;
        }

        var size = RequireInt(item, "size", path);
        return size > 0 ? size : throw new SymbolFormatException("'size' must be greater than 0.", path + ".size");
    }

    private static void WritePin(Utf8JsonWriter w, SymbolPin pin)
    {
        w.WriteStartObject();
        w.WriteString("name", pin.Name);
        WritePoint(w, "position", pin.Position);
        if (pin.Number is not null)
        {
            w.WriteString("number", pin.Number);
        }

        w.WriteEndObject();
    }

    private static void WritePrimitive(Utf8JsonWriter w, SymbolPrimitive primitive)
    {
        w.WriteStartObject();
        switch (primitive)
        {
            case SymbolLine line:
                w.WriteString("type", "line");
                WritePoint(w, "a", line.A);
                WritePoint(w, "b", line.B);
                WriteStyle(w, line.Style);
                break;
            case SymbolRect rect:
                w.WriteString("type", "rect");
                WritePoint(w, "a", rect.A);
                WritePoint(w, "b", rect.B);
                WriteFlag(w, "filled", rect.Filled);
                WriteStyle(w, rect.Style);
                break;
            case SymbolEllipse ellipse:
                w.WriteString("type", "ellipse");
                WritePoint(w, "a", ellipse.A);
                WritePoint(w, "b", ellipse.B);
                WriteFlag(w, "filled", ellipse.Filled);
                WriteStyle(w, ellipse.Style);
                break;
            case SymbolArc arc:
                w.WriteString("type", "arc");
                WritePoint(w, "a", arc.A);
                WritePoint(w, "b", arc.B);
                WritePoint(w, "start", arc.Start);
                WritePoint(w, "end", arc.End);
                WriteStyle(w, arc.Style);
                break;
            case SymbolPolygon polygon:
                w.WriteString("type", "polygon");
                w.WriteStartArray("points");
                foreach (var point in polygon.Points)
                {
                    w.WriteStartArray();
                    w.WriteNumberValue(point.X);
                    w.WriteNumberValue(point.Y);
                    w.WriteEndArray();
                }

                w.WriteEndArray();
                WriteFlag(w, "closed", polygon.Closed);
                WriteFlag(w, "filled", polygon.Filled);
                WriteStyle(w, polygon.Style);
                break;
            case SymbolText text:
                w.WriteString("type", "text");
                WritePoint(w, "anchor", text.Anchor);
                w.WriteString("text", text.Text);
                WriteText(w, text.Alignment, text.Vertical, text.Size);
                WriteFlag(w, "overline", text.Overline);
                break;
            case SymbolField field:
                w.WriteString("type", "field");
                WritePoint(w, "anchor", field.Anchor);
                w.WriteString("field", field.Field);
                WriteText(w, field.Alignment, field.Vertical, field.Size);
                break;
            default:
                throw new NotSupportedException($"{primitive.GetType().Name} cannot be written.");
        }

        w.WriteEndObject();
    }

    private static void WriteText(Utf8JsonWriter w, TextAlignment alignment, bool vertical, int size)
    {
        if (alignment != TextAlignment.Left)
        {
            w.WriteString("align", Alignments.Single(a => a.Value == alignment).Key);
        }

        WriteFlag(w, "vertical", vertical);
        if (size != SymbolText.DefaultSize)
        {
            w.WriteNumber("size", size);
        }
    }

    private static void WriteStyle(Utf8JsonWriter w, LineStyle style)
    {
        if (style != LineStyle.Solid)
        {
            w.WriteString("style", Styles.Single(s => s.Value == style).Key);
        }
    }

    private static void WriteFlag(Utf8JsonWriter w, string name, bool value)
    {
        if (value)
        {
            w.WriteBoolean(name, true);
        }
    }

    private static void WritePoint(Utf8JsonWriter w, string name, GridPoint point)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(point.X);
        w.WriteNumberValue(point.Y);
        w.WriteEndArray();
    }

    private static void AppendArray(StringBuilder text, string name, IEnumerable<string> items, bool last)
    {
        var list = items.ToList();
        text.Append(CultureInfo.InvariantCulture, $"  {Encode(name)}: [");
        if (list.Count > 0)
        {
            text.Append('\n');
            text.AppendJoin(",\n", list.Select(item => "    " + item));
            text.Append("\n  ");
        }

        text.Append(last ? "]\n" : "],\n");
    }

    private static string Compact(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, CompactOptions))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Encode(string value) => Compact(w => w.WriteStringValue(value));

    private static Diagnostic Located(Diagnostic diagnostic, string? file) =>
        file is null ? diagnostic : diagnostic.At(new SourceLocation(file, 1, 1));

    private static Diagnostic Error(string? file, string path, string message)
    {
        var where = file is null ? path : $"{Path.GetFileName(file)} {path}";
        return Located(Diagnostic.Error(SymbolCodes.InvalidFile, $"{where}: {message}"), file);
    }

    private static IEnumerable<(JsonObject Item, string Path)> Objects(JsonObject obj, string name, string path)
    {
        switch (obj[name])
        {
            case null:
                yield break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var itemPath = string.Create(CultureInfo.InvariantCulture, $"{path}.{name}[{i}]");
                    yield return (array[i] as JsonObject ?? throw new SymbolFormatException("Expected an object.", itemPath), itemPath);
                }

                break;
            default:
                throw new SymbolFormatException($"'{name}' must be an array.", $"{path}.{name}");
        }
    }

    private static string RequireString(JsonObject obj, string name, string path) =>
        obj[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new SymbolFormatException($"'{name}' must be a string.", $"{path}.{name}");

    private static string? OptionalString(JsonObject obj, string name, string path) =>
        obj[name] switch
        {
            null => null,
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            _ => throw new SymbolFormatException($"'{name}' must be a string.", $"{path}.{name}"),
        };

    private static bool OptionalBool(JsonObject obj, string name, string path) =>
        obj[name] switch
        {
            null => false,
            JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
            _ => throw new SymbolFormatException($"'{name}' must be true or false.", $"{path}.{name}"),
        };

    private static int RequireInt(JsonObject obj, string name, string path) =>
        obj[name] is JsonValue value && value.TryGetValue<int>(out var number)
            ? number
            : throw new SymbolFormatException($"'{name}' must be a whole number.", $"{path}.{name}");

    private static GridPoint RequirePoint(JsonObject obj, string name, string path) =>
        ToPoint(obj[name]) ?? throw new SymbolFormatException($"'{name}' must be [x, y] with whole numbers.", $"{path}.{name}");

    private static GridPoint? ToPoint(JsonNode? node) =>
        node is JsonArray { Count: 2 } array &&
        array[0] is JsonValue x && x.TryGetValue<int>(out var px) &&
        array[1] is JsonValue y && y.TryGetValue<int>(out var py)
            ? new GridPoint(px, py)
            : null;

    private sealed class SymbolFormatException(string message, string path) : Exception(message)
    {
        public string Path { get; } = path;
    }
}

/// <summary>Diagnostic codes reported when reading symbols.</summary>
public static class SymbolCodes
{
    public const string InvalidFile = "symbol.invalid-file";
    public const string NewerVersion = "symbol.newer-version";
    public const string UnknownPrimitive = "symbol.unknown-primitive";
}
