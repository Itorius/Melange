using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Melange.Analysis;
using Melange.Core.Units;
using Melange.IO.Json;

namespace Melange.IO;

/// <summary>The project file's own content; sheets are separate files.</summary>
public sealed record ProjectFileContent(
    string Name,
    ImmutableArray<string> SheetPaths,
    ImmutableList<SimulationProfile> Profiles,
    string? PreferredSimulator,
    PreservedJson Preserved,
    bool IsNewerVersion);

/// <summary>Reads and writes <c>.mproj</c> files. Quantities are written in SPICE notation (<c>1m</c>, <c>10meg</c>).</summary>
public static class ProjectSerializer
{
    public const string Format = "melange.project";
    public const int Version = 1;

    private static readonly HashSet<string> RootKeys = ["format", "version", "name", "sheets", "profiles", "simulator"];
    private static readonly HashSet<string> ProfileKeys = ["name", "analysis", "options", "saves", "compressWaveforms"];

    private static readonly Dictionary<string, AcSweepType> Sweeps = new()
    {
        ["dec"] = AcSweepType.Decade,
        ["oct"] = AcSweepType.Octave,
        ["lin"] = AcSweepType.Linear,
    };

    public static string Write(ProjectFileContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return JsonFile.Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("format", Format);
            writer.WriteNumber("version", Version);
            writer.WriteString("name", content.Name);

            writer.WriteStartArray("sheets");
            foreach (var path in content.SheetPaths)
            {
                writer.WriteStringValue(path);
            }

            writer.WriteEndArray();

            writer.WriteStartArray("profiles");
            foreach (var profile in content.Profiles)
            {
                WriteProfile(writer, profile, content.Preserved.Get(ProfileKey(profile.Name)));
            }

            writer.WriteEndArray();

            if (content.PreferredSimulator is not null)
            {
                writer.WriteString("simulator", content.PreferredSimulator);
            }

            JsonFile.WritePreserved(writer, content.Preserved.Get(PreservedJson.Root));
            writer.WriteEndObject();
        });
    }

    public static ProjectFileContent Read(string text, MigrationChain? migrations = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var root = JsonFile.ParseObject(text);
        var newer = FileHeader.CheckAndUpgrade(root, Format, Version, migrations ?? MigrationChain.None);
        try
        {
            return ReadBody(root, newer);
        }
        catch (InvalidFileException e) when (newer)
        {
            throw new InvalidFileException($"{e.Message} (The file was saved by a newer version of Melange.)", e.JsonPath);
        }
    }

    private static ProjectFileContent ReadBody(JsonObject root, bool newer)
    {
        var preserved = PreservedJson.Empty.With(PreservedJson.Root, JsonFile.Unknown(root, RootKeys));

        var sheets = ImmutableArray.CreateBuilder<string>();
        switch (root["sheets"])
        {
            case null:
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    sheets.Add(array[i] is JsonValue v && v.TryGetValue<string>(out var path) && path.Length > 0
                        ? path
                        : throw new InvalidFileException("A sheet path must be a non-empty string.", $"$.sheets[{i}]"));
                }

                break;
            default:
                throw new InvalidFileException("'sheets' must be an array.", "$.sheets");
        }

        var profiles = ImmutableList.CreateBuilder<SimulationProfile>();
        foreach (var (json, path) in JsonFile.Objects(root, "profiles", "$"))
        {
            var profile = ReadProfile(json, path);
            if (profiles.Exists(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidFileException($"There are two profiles named '{profile.Name}'.", $"{path}.name");
            }

            profiles.Add(profile);
            preserved = preserved.With(ProfileKey(profile.Name), JsonFile.Unknown(json, ProfileKeys));
        }

        return new ProjectFileContent(
            JsonFile.RequireString(root, "name", "$"),
            sheets.ToImmutable(),
            profiles.ToImmutable(),
            JsonFile.OptionalString(root, "simulator", "$"),
            preserved,
            newer);
    }

    /// <summary>The <see cref="PreservedJson"/> key of a profile; names ignore case.</summary>
    public static string ProfileKey(string profileName) => "profile:" + profileName.ToUpperInvariant();

    private static void WriteProfile(Utf8JsonWriter writer, SimulationProfile profile, JsonObject? preserved)
    {
        writer.WriteStartObject();
        writer.WriteString("name", profile.Name);
        writer.WriteStartObject("analysis");
        switch (profile.Analysis)
        {
            case OperatingPoint:
                writer.WriteString("type", "op");
                break;
            case DcSweep dc:
                writer.WriteString("type", "dc");
                writer.WriteString("source", dc.Source);
                writer.WriteString("start", Spice(dc.Start));
                writer.WriteString("stop", Spice(dc.Stop));
                writer.WriteString("increment", Spice(dc.Increment));
                break;
            case Ac ac:
                writer.WriteString("type", "ac");
                writer.WriteString("sweep", Sweeps.Single(s => s.Value == ac.Sweep).Key);
                writer.WriteNumber("points", ac.Points);
                writer.WriteString("start", Spice(ac.Start.Value));
                writer.WriteString("stop", Spice(ac.Stop.Value));
                break;
            case Tran tran:
                writer.WriteString("type", "tran");
                writer.WriteString("stop", Spice(tran.Stop.Value));
                WriteOptional(writer, "step", tran.Step?.Value);
                WriteOptional(writer, "start", tran.Start?.Value);
                WriteOptional(writer, "maxStep", tran.MaxStep?.Value);
                if (tran.UseInitialConditions)
                {
                    writer.WriteBoolean("uic", true);
                }

                break;
            default:
                throw new NotSupportedException($"Cannot save analysis {profile.Analysis?.GetType().Name ?? "null"}.");
        }

        writer.WriteEndObject();

        writer.WriteStartObject("options");
        foreach (var (name, value) in profile.Options)
        {
            writer.WriteString(name, value);
        }

        writer.WriteEndObject();

        writer.WriteStartArray("saves");
        foreach (var save in profile.Saves)
        {
            writer.WriteStringValue(save);
        }

        writer.WriteEndArray();
        writer.WriteBoolean("compressWaveforms", profile.CompressWaveforms);
        JsonFile.WritePreserved(writer, preserved);
        writer.WriteEndObject();
    }

    private static SimulationProfile ReadProfile(JsonObject json, string path)
    {
        var name = JsonFile.RequireString(json, "name", path);
        var analysisJson = json["analysis"] as JsonObject ?? throw new InvalidFileException("'analysis' must be an object.", $"{path}.analysis");
        var analysisPath = $"{path}.analysis";
        var type = JsonFile.RequireString(analysisJson, "type", analysisPath);

        SimulationAnalysis analysis = type switch
        {
            "op" => new OperatingPoint(),
            "dc" => new DcSweep(
                JsonFile.RequireString(analysisJson, "source", analysisPath),
                Number(analysisJson, "start", analysisPath),
                Number(analysisJson, "stop", analysisPath),
                Number(analysisJson, "increment", analysisPath)),
            "ac" => new Ac(
                JsonFile.ParseEnum(JsonFile.RequireString(analysisJson, "sweep", analysisPath), Sweeps, $"{analysisPath}.sweep"),
                JsonFile.RequireInt(analysisJson, "points", analysisPath),
                new Frequency(Number(analysisJson, "start", analysisPath)),
                new Frequency(Number(analysisJson, "stop", analysisPath))),
            "tran" => new Tran(
                new Time(Number(analysisJson, "stop", analysisPath)),
                OptionalTime(analysisJson, "step", analysisPath),
                OptionalTime(analysisJson, "start", analysisPath),
                OptionalTime(analysisJson, "maxStep", analysisPath),
                JsonFile.OptionalBool(analysisJson, "uic", analysisPath)),
            _ => throw new InvalidFileException($"'{type}' is not a known analysis type.", $"{analysisPath}.type"),
        };

        var options = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        switch (json["options"])
        {
            case null:
                break;
            case JsonObject obj:
                foreach (var (option, value) in obj)
                {
                    options[option] = value is JsonValue v && v.TryGetValue<string>(out var text)
                        ? text
                        : throw new InvalidFileException($"Option '{option}' must be a string.", $"{path}.options.{option}");
                }

                break;
            default:
                throw new InvalidFileException("'options' must be an object.", $"{path}.options");
        }

        var saves = ImmutableArray.CreateBuilder<string>();
        switch (json["saves"])
        {
            case null:
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    saves.Add(array[i] is JsonValue v && v.TryGetValue<string>(out var save)
                        ? save
                        : throw new InvalidFileException("A saved vector must be a string.", $"{path}.saves[{i}]"));
                }

                break;
            default:
                throw new InvalidFileException("'saves' must be an array.", $"{path}.saves");
        }

        return new SimulationProfile(name, analysis)
        {
            Options = options.ToImmutable(),
            Saves = saves.ToImmutable(),
            CompressWaveforms = JsonFile.OptionalBool(json, "compressWaveforms", path),
        };
    }

    private static string Spice(double value) => EngineeringNotation.FormatSpice(value);

    private static void WriteOptional(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } v)
        {
            writer.WriteString(name, Spice(v));
        }
    }

    private static double Number(JsonObject obj, string name, string path)
    {
        var text = JsonFile.RequireString(obj, name, path);
        return EngineeringNotation.TryParseNumber(text, out var number, out var diagnostic)
            ? number
            : throw new InvalidFileException($"'{text}' is not a number: {diagnostic!.Message}", $"{path}.{name}");
    }

    private static Time? OptionalTime(JsonObject obj, string name, string path) =>
        obj[name] is null ? null : new Time(Number(obj, name, path));
}
