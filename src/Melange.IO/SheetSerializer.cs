using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Melange.Core.Geometry;
using Melange.IO.Json;
using Melange.Schematic;

namespace Melange.IO;

/// <summary>The result of reading a sheet file.</summary>
/// <param name="Sheet">The sheet.</param>
/// <param name="Preserved">Properties that were not understood, to write back on save.</param>
/// <param name="IsNewerVersion">The file is newer than this version of Melange knows; open it read-only.</param>
public sealed record SheetReadResult(Sheet Sheet, PreservedJson Preserved, bool IsNewerVersion);

/// <summary>
/// Reads and writes <c>.msch</c> files (docs/architecture/07-file-formats.md). Output is
/// deterministic: objects sorted by id, properties in a fixed order, LF line ends, so saving an
/// unchanged sheet gives the same bytes.
/// </summary>
public static class SheetSerializer
{
    public const string Format = "melange.schematic";
    public const int Version = 4;

    private static readonly HashSet<string> RootKeys = ["format", "version", "id", "name", "parameters", "couplings", "components", "wires", "labels", "ports", "taps", "texts", "directives"];
    private static readonly HashSet<string> ParameterKeys = ["name", "value", "comment"];
    private static readonly HashSet<string> CouplingKeys = ["id", "name", "inductors", "coefficient"];
    private static readonly HashSet<string> ComponentKeys = ["id", "definition", "designator", "position", "orientation", "properties"];
    private static readonly HashSet<string> WireKeys = ["id", "a", "b"];
    private static readonly HashSet<string> LabelKeys = ["id", "anchor", "name", "scope", "origin", "vertical"];
    private static readonly HashSet<string> PortKeys = ["id", "anchor", "name", "direction", "pin"];
    private static readonly HashSet<string> TapKeys = ["id", "bus", "net", "nets"];
    private static readonly HashSet<string> TextKeys = ["id", "anchor", "text"];

    private static readonly Dictionary<string, LabelScope> Scopes = new() { ["sheet"] = LabelScope.Local, ["global"] = LabelScope.Global };
    private static readonly Dictionary<string, LabelOrigin> Origins = new()
    {
        ["bottom-left"] = LabelOrigin.BottomLeft,
        ["bottom"] = LabelOrigin.BottomCenter,
        ["bottom-right"] = LabelOrigin.BottomRight,
        ["left"] = LabelOrigin.MiddleLeft,
        ["center"] = LabelOrigin.Center,
        ["right"] = LabelOrigin.MiddleRight,
        ["top-left"] = LabelOrigin.TopLeft,
        ["top"] = LabelOrigin.TopCenter,
        ["top-right"] = LabelOrigin.TopRight,
    };

    private static readonly Dictionary<string, PortDirection> Directions = new()
    {
        ["input"] = PortDirection.Input,
        ["output"] = PortDirection.Output,
        ["bidirectional"] = PortDirection.Bidirectional,
    };

    public static string Write(Sheet sheet, PreservedJson? preserved = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        preserved ??= PreservedJson.Empty;

        return JsonFile.Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("format", Format);

            // Files without anything new stay readable for older versions, which would leave parameters or couplings out of the circuit
            // and take a bus for one net.
            writer.WriteNumber("version", HasBuses(sheet) ? Version : !sheet.Couplings.IsEmpty ? 3 : sheet.Parameters.IsEmpty ? 1 : 2);
            writer.WriteString("id", sheet.Id.ToString());
            writer.WriteString("name", sheet.Name);
            if (!sheet.Parameters.IsEmpty)
            {
                writer.WriteStartArray("parameters");
                foreach (var parameter in sheet.Parameters)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", parameter.Name);
                    writer.WriteString("value", parameter.Value);
                    if (parameter.Comment is not null)
                    {
                        writer.WriteString("comment", parameter.Comment);
                    }

                    JsonFile.WritePreserved(writer, preserved.Get(ParameterKey(sheet.Id, parameter.Name)));
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            if (!sheet.Couplings.IsEmpty)
            {
                writer.WriteStartArray("couplings");
                foreach (var coupling in sheet.Couplings)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", coupling.Id.ToString());
                    writer.WriteString("name", coupling.Name);
                    writer.WriteStartArray("inductors");
                    foreach (var inductor in coupling.Inductors)
                    {
                        writer.WriteStringValue(inductor.ToString());
                    }

                    writer.WriteEndArray();
                    writer.WriteString("coefficient", coupling.Coefficient);
                    JsonFile.WritePreserved(writer, preserved.Get(coupling.Id.ToString()));
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            WriteArray(writer, "components", sheet.Components, preserved, (w, c) =>
            {
                w.WriteString("definition", c.Definition.ToString());
                w.WriteString("designator", c.Designator);
                JsonFile.WritePoint(w, "position", c.Position);
                w.WriteString("orientation", c.Orientation.ToString());
                w.WriteStartObject("properties");
                foreach (var (name, value) in c.Properties)
                {
                    w.WriteString(name, value);
                }

                w.WriteEndObject();
            });
            WriteArray(writer, "wires", sheet.Wires, preserved, (w, wire) =>
            {
                JsonFile.WritePoint(w, "a", wire.A);
                JsonFile.WritePoint(w, "b", wire.B);
            });
            WriteArray(writer, "labels", sheet.Labels, preserved, (w, l) =>
            {
                JsonFile.WritePoint(w, "anchor", l.Anchor);
                w.WriteString("name", l.Name);
                w.WriteString("scope", Scopes.Single(s => s.Value == l.Scope).Key);
                if (l.Origin != default)
                {
                    w.WriteString("origin", Origins.Single(o => o.Value == l.Origin).Key);
                }

                if (l.Vertical)
                {
                    w.WriteBoolean("vertical", true);
                }
            });
            WriteArray(writer, "ports", sheet.Ports, preserved, (w, p) =>
            {
                JsonFile.WritePoint(w, "anchor", p.Anchor);
                w.WriteString("name", p.Name);
                w.WriteString("direction", Directions.Single(d => d.Value == p.Direction).Key);
                if (p.Pin is { } pin)
                {
                    JsonFile.WritePoint(w, "pin", pin);
                }
            });
            if (sheet.Taps.Any())
            {
                WriteArray(writer, "taps", sheet.Taps, preserved, (w, t) =>
                {
                    JsonFile.WritePoint(w, "bus", t.BusEnd);
                    JsonFile.WritePoint(w, "net", t.NetEnd);
                    if (t.Nets is not null)
                    {
                        w.WriteString("nets", t.Nets);
                    }
                });
            }

            WriteArray(writer, "texts", sheet.Texts, preserved, (w, t) =>
            {
                JsonFile.WritePoint(w, "anchor", t.Anchor);
                w.WriteString("text", t.Text);
            });
            WriteArray(writer, "directives", sheet.Directives, preserved, (w, d) =>
            {
                JsonFile.WritePoint(w, "anchor", d.Anchor);
                w.WriteString("text", d.Text);
            });

            JsonFile.WritePreserved(writer, preserved.Get(RootKey(sheet.Id)));
            writer.WriteEndObject();
        });
    }

    /// <summary>The <see cref="PreservedJson"/> key of a sheet file's own top-level properties.</summary>
    public static string RootKey(Melange.Core.ObjectId sheetId) => "sheet:" + sheetId;

    private static bool HasBuses(Sheet sheet) =>
        sheet.Taps.Any() || sheet.Labels.Select(l => l.Name).Concat(sheet.Ports.Select(p => p.Name)).Any(n => Melange.Core.BusName.TryParse(n, out _));

    private static string ParameterKey(Melange.Core.ObjectId sheetId, string name) => $"parameter:{sheetId}:{name.ToUpperInvariant()}";

    /// <summary>Reads a sheet; throws <see cref="InvalidFileException"/> when the file is malformed.</summary>
    public static SheetReadResult Read(string text, MigrationChain? migrations = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var root = JsonFile.ParseObject(text);
        var newer = FileHeader.CheckAndUpgrade(root, Format, Version, migrations ?? MigrationChain.Default);

        try
        {
            return ReadBody(root, newer);
        }
        catch (InvalidFileException e) when (newer)
        {
            throw new InvalidFileException($"{e.Message} (The file was saved by a newer version of Melange.)", e.JsonPath);
        }
    }

    private static SheetReadResult ReadBody(JsonObject root, bool newer)
    {
        var sheetId = JsonFile.RequireId(root, "$");
        var preserved = PreservedJson.Empty.With(RootKey(sheetId), JsonFile.Unknown(root, RootKeys));
        var objects = new List<SheetObject>();
        var ids = new HashSet<Melange.Core.ObjectId> { sheetId };

        void Add(SheetObject item, JsonObject json, IReadOnlySet<string> known, string path)
        {
            if (!ids.Add(item.Id))
            {
                throw new InvalidFileException($"The id {item.Id} is used twice.", $"{path}.id");
            }

            objects.Add(item);
            preserved = preserved.With(item.Id.ToString(), JsonFile.Unknown(json, known));
        }

        var parameters = ImmutableList.CreateBuilder<SheetParameter>();
        foreach (var (json, path) in JsonFile.Objects(root, "parameters", "$"))
        {
            var parameter = new SheetParameter(JsonFile.RequireString(json, "name", path), JsonFile.RequireString(json, "value", path)) { Comment = JsonFile.OptionalString(json, "comment", path) };
            if (parameter.Problem is { } problem)
            {
                throw new InvalidFileException(problem, path);
            }

            if (parameters.Exists(p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidFileException($"There are two parameters named '{parameter.Name}'.", $"{path}.name");
            }

            parameters.Add(parameter);
            preserved = preserved.With(ParameterKey(sheetId, parameter.Name), JsonFile.Unknown(json, ParameterKeys));
        }

        foreach (var (json, path) in JsonFile.Objects(root, "components", "$"))
        {
            var definitionText = JsonFile.RequireString(json, "definition", path);
            if (!ComponentRef.TryParse(definitionText, out var definition))
            {
                throw new InvalidFileException($"'{definitionText}' is not a component reference ('source:name').", $"{path}.definition");
            }

            var orientationText = JsonFile.OptionalString(json, "orientation", path) ?? "R0";
            if (!Orientation.TryParse(orientationText, out var orientation))
            {
                throw new InvalidFileException($"'{orientationText}' is not an orientation.", $"{path}.orientation");
            }

            var properties = PropertyBag.Empty;
            switch (json["properties"])
            {
                case null:
                    break;
                case JsonObject bag:
                    foreach (var (name, value) in bag)
                    {
                        if (string.IsNullOrWhiteSpace(name) || properties.ContainsKey(name))
                        {
                            throw new InvalidFileException($"Property name '{name}' is empty or appears twice (names ignore case).", $"{path}.properties");
                        }

                        properties = value is JsonValue v && v.TryGetValue<string>(out var s)
                            ? properties.Set(name, s)
                            : throw new InvalidFileException($"Property '{name}' must be a string.", $"{path}.properties.{name}");
                    }

                    break;
                default:
                    throw new InvalidFileException("'properties' must be an object.", $"{path}.properties");
            }

            Add(new ComponentInstance(JsonFile.RequireId(json, path), definition, JsonFile.RequireString(json, "designator", path),
                    JsonFile.RequirePoint(json, "position", path), orientation, properties),
                json, ComponentKeys, path);
        }

        foreach (var (json, path) in JsonFile.Objects(root, "wires", "$"))
        {
            Add(new Wire(JsonFile.RequireId(json, path), JsonFile.RequirePoint(json, "a", path), JsonFile.RequirePoint(json, "b", path)), json, WireKeys, path);
        }

        foreach (var (json, path) in JsonFile.Objects(root, "labels", "$"))
        {
            var scope = JsonFile.ParseEnum(JsonFile.OptionalString(json, "scope", path) ?? "sheet", Scopes, $"{path}.scope");
            Add(new NetLabel(JsonFile.RequireId(json, path), JsonFile.RequirePoint(json, "anchor", path), JsonFile.RequireString(json, "name", path), scope)
            {
                Origin = JsonFile.ParseEnum(JsonFile.OptionalString(json, "origin", path) ?? "bottom-left", Origins, $"{path}.origin"),
                Vertical = JsonFile.OptionalBool(json, "vertical", path),
            }, json, LabelKeys, path);
        }

        foreach (var (json, path) in JsonFile.Objects(root, "ports", "$"))
        {
            var direction = JsonFile.ParseEnum(JsonFile.OptionalString(json, "direction", path) ?? "bidirectional", Directions, $"{path}.direction");
            Add(new Port(JsonFile.RequireId(json, path), JsonFile.RequirePoint(json, "anchor", path), JsonFile.RequireString(json, "name", path), direction)
            {
                Pin = json["pin"] is null ? null : JsonFile.RequirePoint(json, "pin", path),
            }, json, PortKeys, path);
        }

        foreach (var (json, path) in JsonFile.Objects(root, "taps", "$"))
        {
            Add(new BusTap(JsonFile.RequireId(json, path), JsonFile.RequirePoint(json, "bus", path), JsonFile.RequirePoint(json, "net", path), JsonFile.OptionalString(json, "nets", path)), json, TapKeys, path);
        }

        foreach (var (json, path) in JsonFile.Objects(root, "texts", "$"))
        {
            Add(new TextItem(JsonFile.RequireId(json, path), JsonFile.RequirePoint(json, "anchor", path), JsonFile.RequireString(json, "text", path)), json, TextKeys, path);
        }

        foreach (var (json, path) in JsonFile.Objects(root, "directives", "$"))
        {
            Add(new Directive(JsonFile.RequireId(json, path), JsonFile.RequirePoint(json, "anchor", path), JsonFile.RequireString(json, "text", path)), json, TextKeys, path);
        }

        // An inductor that is not on the sheet, as after merging two versions of a file, is a problem of the circuit and no reason not to open it.
        var couplings = ImmutableList.CreateBuilder<InductorCoupling>();
        foreach (var (json, path) in JsonFile.Objects(root, "couplings", "$"))
        {
            var inductors = json["inductors"] is JsonArray array
                ? array.Select((item, i) => item is JsonValue value && value.TryGetValue<string>(out var text) && Melange.Core.ObjectId.TryParse(text, out var id)
                    ? id : throw new InvalidFileException("An inductor must be given by its id.", $"{path}.inductors[{i}]"))
                : throw new InvalidFileException("'inductors' must be a list of ids.", $"{path}.inductors");
            var coupling = new InductorCoupling(JsonFile.RequireId(json, path), JsonFile.RequireString(json, "name", path), [.. inductors], JsonFile.RequireString(json, "coefficient", path));
            if (coupling.Problem is { } problem)
            {
                throw new InvalidFileException(problem, path);
            }

            if (!ids.Add(coupling.Id))
            {
                throw new InvalidFileException($"The id {coupling.Id} is used twice.", $"{path}.id");
            }

            couplings.Add(coupling);
            preserved = preserved.With(coupling.Id.ToString(), JsonFile.Unknown(json, CouplingKeys));
        }

        var sheet = new Sheet(sheetId, JsonFile.RequireString(root, "name", "$")) { Parameters = parameters.ToImmutable(), Couplings = couplings.ToImmutable() }.With(objects);
        return new SheetReadResult(sheet, preserved, newer);
    }

    private static void WriteArray<T>(Utf8JsonWriter writer, string name, IEnumerable<T> items, PreservedJson preserved, Action<Utf8JsonWriter, T> body)
        where T : SheetObject
    {
        writer.WriteStartArray(name);
        foreach (var item in items.OrderBy(i => i.Id))
        {
            writer.WriteStartObject();
            writer.WriteString("id", item.Id.ToString());
            body(writer, item);
            JsonFile.WritePreserved(writer, preserved.Get(item.Id.ToString()));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
