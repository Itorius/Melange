using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Melange.Core.Diagnostics;
using Melange.Schematic;

namespace Melange.Mcp;

/// <summary>What the tools answer with: compact JSON, without nulls and with numbers to the digits that mean something.</summary>
internal static class AgentJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase), new NumberConverter() },
    };

    public static string Write(object value) => JsonSerializer.Serialize(value, value.GetType(), Options);

    /// <summary>Seven digits are more than a simulation is good for; NaN and infinity have no number in JSON and become null.</summary>
    private sealed class NumberConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
        {
            if (double.IsFinite(value))
            {
                writer.WriteRawValue(value.ToString("G7", CultureInfo.InvariantCulture), skipInputValidation: true);
            }
            else
            {
                writer.WriteNullValue();
            }
        }
    }
}

/// <summary>A problem, with the parts and labels it is about by the names the tools take.</summary>
internal sealed record ProblemView(DiagnosticSeverity Severity, string Code, string Message, IReadOnlyList<ObjectView>? Objects, int? NetlistLine)
{
    public static IReadOnlyList<ProblemView> Of(IEnumerable<Diagnostic> diagnostics, SchematicDocument document) =>
        [.. diagnostics.Select(d => new ProblemView(d.Severity, d.Code, d.Message,
            d.Objects.Count == 0 ? null : [.. d.Objects.Select(id => ObjectView.Of(id, document))],
            d.Location?.File is null ? null : d.Location?.Line))];
}

/// <summary>An object on a sheet.</summary>
internal sealed record ObjectView(string Name, string Id, string? Sheet)
{
    public static ObjectView Of(Core.ObjectId id, SchematicDocument document)
    {
        var sheet = document.FindSheetOf(id);
        return new ObjectView(sheet?.Find(id)?.Describe() ?? document.DescribeDefinition(id) ?? "deleted", id.ToString(), sheet?.Name);
    }
}
