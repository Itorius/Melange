using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.IO.Json;

/// <summary>Shared reading and writing helpers for Melange's JSON files.</summary>
internal static class JsonFile
{
    public static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        // Content files are not HTML: keep µ, Ω and quotes readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = false };

    /// <summary>Writes a document with <paramref name="write"/> and returns UTF-8 text ending in a newline.</summary>
    public static string Write(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    public static JsonObject ParseObject(string text)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text, NodeOptions, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e)
        {
            throw new InvalidFileException($"The file is not valid JSON: {e.Message}", "$");
        }
        catch (ArgumentException e)
        {
            // JsonObject rejects duplicate property names.
            throw new InvalidFileException($"The file is not valid: {e.Message}", "$");
        }

        return node as JsonObject ?? throw new InvalidFileException("The file must contain a JSON object.", "$");
    }

    public static void WritePoint(Utf8JsonWriter writer, string name, GridPoint point)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        writer.WriteNumberValue(point.X);
        writer.WriteNumberValue(point.Y);
        writer.WriteEndArray();
    }

    /// <summary>Writes properties that were not understood when the object was read, in their original order.</summary>
    public static void WritePreserved(Utf8JsonWriter writer, JsonObject? preserved)
    {
        if (preserved is null)
        {
            return;
        }

        foreach (var (name, value) in preserved)
        {
            writer.WritePropertyName(name);
            if (value is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                value.WriteTo(writer);
            }
        }
    }

    /// <summary>The properties of <paramref name="obj"/> other than <paramref name="known"/>, or null when there are none.</summary>
    public static JsonObject? Unknown(JsonObject obj, IReadOnlySet<string> known)
    {
        JsonObject? extra = null;
        foreach (var (name, value) in obj)
        {
            if (!known.Contains(name))
            {
                extra ??= [];
                extra[name] = value?.DeepClone();
            }
        }

        return extra;
    }

    public static string RequireString(JsonObject obj, string name, string path) =>
        obj[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw new InvalidFileException($"'{name}' must be a string.", $"{path}.{name}");

    public static string? OptionalString(JsonObject obj, string name, string path) =>
        obj[name] switch
        {
            null => null,
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            _ => throw new InvalidFileException($"'{name}' must be a string.", $"{path}.{name}"),
        };

    public static bool OptionalBool(JsonObject obj, string name, string path) =>
        obj[name] switch
        {
            null => false,
            JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
            _ => throw new InvalidFileException($"'{name}' must be true or false.", $"{path}.{name}"),
        };

    public static int RequireInt(JsonObject obj, string name, string path) =>
        obj[name] is JsonValue value && value.TryGetValue<int>(out var number)
            ? number
            : throw new InvalidFileException($"'{name}' must be a whole number.", $"{path}.{name}");

    public static ObjectId RequireId(JsonObject obj, string path)
    {
        var text = RequireString(obj, "id", path);
        return ObjectId.TryParse(text, out var id) && !id.IsEmpty ? id : throw new InvalidFileException($"'{text}' is not a valid id.", $"{path}.id");
    }

    public static GridPoint RequirePoint(JsonObject obj, string name, string path) =>
        obj[name] is JsonArray { Count: 2 } array &&
        array[0] is JsonValue x && x.TryGetValue<int>(out var px) &&
        array[1] is JsonValue y && y.TryGetValue<int>(out var py)
            ? new GridPoint(px, py)
            : throw new InvalidFileException($"'{name}' must be [x, y] with whole numbers.", $"{path}.{name}");

    public static IEnumerable<(JsonObject Item, string Path)> Objects(JsonObject obj, string name, string path)
    {
        switch (obj[name])
        {
            case null:
                yield break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var itemPath = string.Create(CultureInfo.InvariantCulture, $"{path}.{name}[{i}]");
                    yield return (array[i] as JsonObject ?? throw new InvalidFileException("Expected an object.", itemPath), itemPath);
                }

                break;
            default:
                throw new InvalidFileException($"'{name}' must be an array.", $"{path}.{name}");
        }
    }

    public static TEnum ParseEnum<TEnum>(string text, IReadOnlyDictionary<string, TEnum> names, string path)
        where TEnum : struct, Enum =>
        names.TryGetValue(text, out var value)
            ? value
            : throw new InvalidFileException($"'{text}' is not one of {string.Join(", ", names.Keys)}.", path);
}

/// <summary>A file that could not be read; <see cref="JsonPath"/> says where in the file.</summary>
public sealed class InvalidFileException : Exception
{
    public InvalidFileException()
    {
    }

    public InvalidFileException(string message)
        : base(message)
    {
    }

    public InvalidFileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public InvalidFileException(string message, string jsonPath)
        : base(message)
    {
        JsonPath = jsonPath;
    }

    public string JsonPath { get; } = "$";
}
