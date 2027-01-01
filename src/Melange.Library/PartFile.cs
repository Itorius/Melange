using System.Collections.Immutable;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Library.Symbols;
using Melange.Library.VerilogA;

namespace Melange.Library;

/// <summary>A part with all it needs: its definition, which gives the text of its model, and its symbol.</summary>
/// <param name="Reference">What schematics call it.</param>
/// <param name="Definition">The definition.</param>
/// <param name="Symbol">The symbol; null when the part has none.</param>
public sealed record PartContent(string Reference, ComponentDefinition Definition, SymbolDefinition? Symbol);

/// <summary>What reading a part file gave.</summary>
/// <param name="Part">The part; null when it could not be read.</param>
/// <param name="Problem">Why it could not be read.</param>
/// <param name="IsNewerVersion">The file is newer than this version of Melange knows.</param>
public sealed record PartReadResult(PartContent? Part, string? Problem, bool IsNewerVersion);

/// <summary>
/// Reads and writes <c>.mpart</c> files (docs/architecture/07-file-formats.md): one part of a library with its symbol and the
/// SPICE text of its model, so that it works without that library. Output is deterministic. Reading never throws for a bad file.
/// </summary>
public static class PartFile
{
    public const string Format = "melange.part";
    public const int Version = 2;

    // So that an older Melange still opens the parts it can use.
    private const int VersionWithoutVerilogA = 1;
    public const string Extension = ".mpart";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Unit[] Units = [Unit.Ohm, Unit.Farad, Unit.Henry, Unit.Volt, Unit.Ampere, Unit.Second, Unit.Hertz];

    /// <summary>Whether a part can be in a file: not when only the simulator can read its model, or when it is no part of a circuit.</summary>
    public static bool CanWrite(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition is { ModelPath: null, Kind: ComponentKind.Element, WithPrefix: null, VerilogA: null or { CompiledPath: null } };
    }

    /// <param name="reference">What schematics call the part.</param>
    /// <param name="definition">Its definition, for which <see cref="CanWrite"/> holds.</param>
    /// <param name="symbol">Its symbol; null when it has none.</param>
    public static string Write(string reference, ComponentDefinition definition, SymbolDefinition? symbol)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        ArgumentNullException.ThrowIfNull(definition);
        if (!CanWrite(definition))
        {
            throw new ArgumentException($"{definition.Reference} cannot be written to a file.", nameof(definition));
        }

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("format", Format);
            w.WriteNumber("version", definition.VerilogA is null ? VersionWithoutVerilogA : Version);
            w.WriteString("reference", reference);
            WriteText(w, "description", definition.Description);
            w.WriteString("prefix", definition.SpicePrefix);
            w.WriteString("template", definition.Template.Text);
            if (!definition.DialectTemplates.IsEmpty)
            {
                w.WriteStartObject("dialects");
                foreach (var (dialect, template) in definition.DialectTemplates.OrderBy(t => t.Key, StringComparer.Ordinal))
                {
                    w.WriteString(dialect, template.Text);
                }

                w.WriteEndObject();
            }

            WriteText(w, "modelParameter", definition.ModelParameter);
            WriteText(w, "unconnectedNode", definition.UnconnectedNode);
            w.WriteStartArray("pins");
            foreach (var pin in definition.Pins)
            {
                w.WriteStartObject();
                w.WriteString("name", pin.Name);
                w.WriteStartArray("position");
                w.WriteNumberValue(pin.Position.X);
                w.WriteNumberValue(pin.Position.Y);
                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("parameters");
            foreach (var parameter in definition.Parameters)
            {
                WriteParameter(w, parameter);
            }

            w.WriteEndArray();
            if (symbol is not null)
            {
                w.WritePropertyName("symbol");
                w.WriteRawValue(Indent(SymbolFile.Write(symbol)));
            }

            if (definition.ModelText is { } model)
            {
                WriteLines(w, "model", model());
            }

            if (definition.VerilogA is { } verilog)
            {
                WriteVerilogA(w, verilog.Current());
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    public static PartReadResult Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var newer = false;
        try
        {
            var root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false }) as JsonObject
                ?? throw new FormatException("it must contain a JSON object.");
            if (Text(root, "format") != Format)
            {
                throw new FormatException($"it is not a '{Format}' file.");
            }

            var version = root["version"] is JsonValue v && v.TryGetValue<int>(out var number) && number > 0 ? number : throw new FormatException("'version' is not valid.");
            newer = version > Version;
            return new PartReadResult(ReadPart(root), null, newer);
        }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException)
        {
            return new PartReadResult(null, e.Message, newer);
        }
    }

    private static PartContent ReadPart(JsonObject root)
    {
        var reference = Text(root, "reference");
        var colon = reference.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == reference.Length - 1)
        {
            throw new FormatException($"'{reference}' is not a reference to a part.");
        }

        var (source, name) = (reference[..colon], reference[(colon + 1)..]);
        var pins = Objects(root, "pins").Select(p => new PinDefinition(Text(p, "name"), Point(p, "position"))).ToImmutableArray();
        SymbolDefinition? symbol = null;
        if (root["symbol"] is { } drawn)
        {
            var read = SymbolFile.Read(drawn.ToJsonString(), source);
            symbol = read.Symbol ?? throw new FormatException($"its symbol cannot be read. {string.Join(' ', read.Diagnostics.Select(d => d.Message))}");
        }

        var model = root["model"] is null ? null : Lines(root, "model");

        var definition = new ComponentDefinition(source, name, Text(root, "prefix"), pins, [.. Objects(root, "parameters").Select(ReadParameter)], Line(Text(root, "template")))
        {
            Description = Optional(root, "description") ?? "",
            DialectTemplates = root["dialects"] switch
            {
                null => ImmutableDictionary<string, SpiceTemplate>.Empty,
                JsonObject dialects => dialects.ToImmutableDictionary(d => d.Key, d => SpiceTemplate.Parse(Line(Text(dialects, d.Key)))),
                _ => throw new FormatException("'dialects' must be an object."),
            },
            ModelParameter = Optional(root, "modelParameter"),
            UnconnectedNode = Optional(root, "unconnectedNode") is { } node ? OneWord(node) : null,
            ModelText = model is null ? null : () => model,
            VerilogA = root["verilogA"] switch
            {
                null => null,
                JsonObject verilog => ReadVerilogA(verilog),
                _ => throw new FormatException("'verilogA' must be an object."),
            },
        };
        return new PartContent(reference, definition, symbol);
    }

    private static void WriteVerilogA(Utf8JsonWriter w, VerilogAModel model)
    {
        w.WriteStartObject("verilogA");
        w.WriteString("module", model.Module);
        if (!model.InstanceParameters.IsEmpty)
        {
            w.WriteStartArray("instanceParameters");
            foreach (var name in model.InstanceParameters.Order(StringComparer.Ordinal))
            {
                w.WriteStringValue(name);
            }

            w.WriteEndArray();
        }

        w.WriteStartArray("files");
        foreach (var file in model.Files)
        {
            w.WriteStartObject();
            w.WriteString("name", file.Name);
            WriteLines(w, "text", file.Text);
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static VerilogAModel ReadVerilogA(JsonObject item) =>
        VerilogAModel.FromSource(Text(item, "module"), [.. Objects(item, "files").Select(f => new VerilogAFile(Text(f, "name"), Lines(f, "text")))]) with
        {
            InstanceParameters = item["instanceParameters"] switch
            {
                null => [],
                JsonArray names => [.. names.Select(n => n is JsonValue v && v.TryGetValue<string>(out var name) ? name : throw new FormatException("'instanceParameters' must be names."))],
                _ => throw new FormatException("'instanceParameters' must be an array."),
            },
            IsFromProject = true,
        };

    /// <summary>Writes a line each, so that a model can be read and compared.</summary>
    private static void WriteLines(Utf8JsonWriter w, string name, string text)
    {
        w.WriteStartArray(name);
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            w.WriteStringValue(line);
        }

        w.WriteEndArray();
    }

    private static string Lines(JsonObject item, string name) => item[name] is JsonArray array
        ? string.Join('\n', array.Select(l => l is JsonValue v && v.TryGetValue<string>(out var line) ? line : throw new FormatException($"'{name}' must be lines of text.")))
        : throw new FormatException($"'{name}' must be an array.");

    /// <summary>A template, which must be the line of one element: a project from somebody else must not get other statements into the netlist through its parts.</summary>
    private static string Line(string template) =>
        template.StartsWith("{name} ", StringComparison.OrdinalIgnoreCase) && !template.Any(char.IsControl) ? template : throw new FormatException($"'{template}' is not the line of one part.");

    private static string OneWord(string text) => text.Length > 0 && !text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ? text : throw new FormatException($"'{text}' is not a node.");

    private static void WriteParameter(Utf8JsonWriter w, ParameterDefinition parameter)
    {
        w.WriteStartObject();
        w.WriteString("name", parameter.Name);
        WriteText(w, "displayName", parameter.DisplayName);
        w.WriteString("kind", parameter.Kind.ToString());
        WriteText(w, "unit", parameter.Unit?.Name);
        WriteFlag(w, "required", parameter.Required);
        WriteText(w, "default", parameter.Default);
        WriteText(w, "inherited", parameter.Inherited);
        WriteText(w, "description", parameter.Description);
        WriteFlag(w, "notWritten", !parameter.IsWritten);
        WriteFlag(w, "allowsEquation", parameter.AllowsEquation);
        w.WriteEndObject();
    }

    private static ParameterDefinition ReadParameter(JsonObject item)
    {
        var kind = Text(item, "kind");
        var unit = Optional(item, "unit");
        return new ParameterDefinition(
            Text(item, "name"),
            Enum.GetValues<ParameterKind>().Cast<ParameterKind?>().FirstOrDefault(k => k.ToString() == kind) ?? throw new FormatException($"'{kind}' is not a kind of parameter."),
            unit is null ? null : Array.Find(Units, u => u.Name == unit) ?? throw new FormatException($"'{unit}' is not a unit."),
            Flag(item, "required"),
            Optional(item, "default"),
            Optional(item, "description") ?? "")
        {
            DisplayName = Optional(item, "displayName"),
            Inherited = Optional(item, "inherited"),
            IsWritten = !Flag(item, "notWritten"),
            AllowsEquation = Flag(item, "allowsEquation"),
        };
    }

    private static void WriteText(Utf8JsonWriter w, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            w.WriteString(name, value);
        }
    }

    private static void WriteFlag(Utf8JsonWriter w, string name, bool value)
    {
        if (value)
        {
            w.WriteBoolean(name, true);
        }
    }

    private static string Indent(string json) => json.TrimEnd('\n').Replace("\n", "\n  ", StringComparison.Ordinal);

    private static string Text(JsonObject item, string name) => Optional(item, name) ?? throw new FormatException($"'{name}' is missing.");

    private static string? Optional(JsonObject item, string name) => item[name] switch
    {
        null => null,
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        _ => throw new FormatException($"'{name}' must be a string."),
    };

    private static bool Flag(JsonObject item, string name) => item[name] switch
    {
        null => false,
        JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
        _ => throw new FormatException($"'{name}' must be true or false."),
    };

    private static GridPoint Point(JsonObject item, string name) =>
        item[name] is JsonArray { Count: 2 } point && point[0] is JsonValue x && x.TryGetValue<int>(out var px) && point[1] is JsonValue y && y.TryGetValue<int>(out var py)
            ? new GridPoint(px, py)
            : throw new FormatException($"'{name}' must be [x, y] with whole numbers.");

    private static IEnumerable<JsonObject> Objects(JsonObject root, string name) => root[name] switch
    {
        null => [],
        JsonArray array => array.Select(i => i as JsonObject ?? throw new FormatException($"'{name}' must have objects.")),
        _ => throw new FormatException($"'{name}' must be an array."),
    };
}
