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
    bool IsNewerVersion)
{
    /// <summary>The file with the project's models, relative to its folder with <c>/</c> separators; null when it has none.</summary>
    public string? ModelsPath { get; init; }

    /// <summary>The files with the project's own parts, relative to its folder with <c>/</c> separators.</summary>
    public ImmutableArray<string> PartPaths { get; init; } = [];

    /// <summary>The profile picked to run, by name.</summary>
    public string? ActiveProfile { get; init; }

    /// <summary>How each profile's results were last plotted.</summary>
    public ImmutableDictionary<string, PlotLayout> PlotLayouts { get; init; } = ImmutableDictionary.Create<string, PlotLayout>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The expressions with a name.</summary>
    public ImmutableList<NamedExpression> Expressions { get; init; } = [];

    /// <summary>Result files kept with the project, relative to its folder or as full paths, with <c>/</c> separators.</summary>
    public ImmutableList<string> ResultFiles { get; init; } = [];
}

/// <summary>Reads and writes <c>.mproj</c> files. Quantities are written in SPICE notation (<c>1m</c>, <c>10meg</c>).</summary>
public static class ProjectSerializer
{
    public const string Format = "melange.project";
    public const int Version = 4;

    private static readonly HashSet<string> RootKeys = ["format", "version", "name", "sheets", "models", "parts", "profiles", "activeProfile", "plotLayouts", "expressions", "resultFiles", "simulator"];
    private static readonly HashSet<string> ProfileKeys = ["name", "analysis", "options", "saves", "sweeps", "tolerance", "measurements", "optimization", "compressWaveforms"];

    private static readonly Dictionary<string, AcSweepType> Sweeps = new()
    {
        ["dec"] = AcSweepType.Decade,
        ["oct"] = AcSweepType.Octave,
        ["lin"] = AcSweepType.Linear,
        ["list"] = AcSweepType.List,
    };

    public static string Write(ProjectFileContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return JsonFile.Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("format", Format);

            // A project without anything new stays readable for older versions, which would leave the models and parts out of the circuit and do not know the newer analyses.
            writer.WriteNumber("version", content.Profiles.Exists(p => p.Analysis is TransferFunction or SParameters) ? Version : !content.PartPaths.IsEmpty ? 3 : content.ModelsPath is null ? 1 : 2);
            writer.WriteString("name", content.Name);

            writer.WriteStartArray("sheets");
            foreach (var path in content.SheetPaths)
            {
                writer.WriteStringValue(path);
            }

            writer.WriteEndArray();

            if (content.ModelsPath is not null)
            {
                writer.WriteString("models", content.ModelsPath);
            }

            if (!content.PartPaths.IsEmpty)
            {
                writer.WriteStartArray("parts");
                foreach (var path in content.PartPaths)
                {
                    writer.WriteStringValue(path);
                }

                writer.WriteEndArray();
            }

            writer.WriteStartArray("profiles");
            foreach (var profile in content.Profiles)
            {
                WriteProfile(writer, profile, content.Preserved.Get(ProfileKey(profile.Name)));
            }

            writer.WriteEndArray();

            if (content.ActiveProfile is not null)
            {
                writer.WriteString("activeProfile", content.ActiveProfile);
            }

            if (!content.PlotLayouts.IsEmpty)
            {
                writer.WriteStartObject("plotLayouts");
                foreach (var (profile, layout) in content.PlotLayouts.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                {
                    writer.WriteStartObject(profile);
                    if (layout.Plot is not null)
                    {
                        writer.WriteString("plot", layout.Plot);
                    }

                    writer.WriteStartArray("vectors");
                    foreach (var vector in layout.Vectors)
                    {
                        writer.WriteStringValue(vector);
                    }

                    writer.WriteEndArray();
                    if (!layout.Expressions.IsEmpty)
                    {
                        writer.WriteStartArray("expressions");
                        foreach (var expression in layout.Expressions)
                        {
                            writer.WriteStringValue(expression);
                        }

                        writer.WriteEndArray();
                    }

                    if (layout.XLogarithmic)
                    {
                        writer.WriteBoolean("logX", true);
                    }

                    if (!layout.StackedAxes)
                    {
                        writer.WriteBoolean("stacked", false);
                    }

                    if (layout.Nyquist)
                    {
                        writer.WriteBoolean("nyquist", true);
                    }

                    if (layout.Spectrum is { } spectrum)
                    {
                        writer.WriteStartObject("spectrum");
                        writer.WriteString("window", spectrum.Window);
                        WriteOptional(writer, "start", spectrum.Start);
                        WriteOptional(writer, "stop", spectrum.Stop);
                        WriteOptional(writer, "fundamental", spectrum.Fundamental);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            if (!content.Expressions.IsEmpty)
            {
                writer.WriteStartArray("expressions");
                foreach (var (name, formula) in content.Expressions)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", name);
                    writer.WriteString("formula", formula);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            if (!content.ResultFiles.IsEmpty)
            {
                writer.WriteStartArray("resultFiles");
                foreach (var file in content.ResultFiles)
                {
                    writer.WriteStringValue(file);
                }

                writer.WriteEndArray();
            }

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

    private static ProjectFileContent ReadBody(JsonObject root, bool newer)
    {
        var preserved = PreservedJson.Empty.With(PreservedJson.Root, JsonFile.Unknown(root, RootKeys));

        var sheets = ReadPaths(root, "sheets");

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
            sheets,
            profiles.ToImmutable(),
            JsonFile.OptionalString(root, "simulator", "$"),
            preserved,
            newer)
        {
            ModelsPath = JsonFile.OptionalString(root, "models", "$"),
            PartPaths = ReadPaths(root, "parts"),
            ActiveProfile = JsonFile.OptionalString(root, "activeProfile", "$"),
            PlotLayouts = ReadPlotLayouts(root),
            Expressions = ReadExpressions(root),
            ResultFiles = root["resultFiles"] is JsonArray files ? [.. files.Select(f => f is JsonValue v && v.TryGetValue<string>(out var file) ? file : null).OfType<string>().Where(f => f.Length > 0)] : [],
        };
    }

    /// <summary>A list of files.</summary>
    private static ImmutableArray<string> ReadPaths(JsonObject root, string name) => root[name] switch
    {
        null => [],
        JsonArray array => [.. array.Select((item, i) => item is JsonValue v && v.TryGetValue<string>(out var path) && path.Length > 0
            ? path
            : throw new InvalidFileException("A path must be a non-empty string.", $"$.{name}[{i}]"))],
        _ => throw new InvalidFileException($"'{name}' must be an array.", $"$.{name}"),
    };

    /// <summary>The named expressions; those that cannot be read, or have the name of an earlier one, are left out.</summary>
    private static ImmutableList<NamedExpression> ReadExpressions(JsonObject root) =>
        root["expressions"] is not JsonArray items ? []
        : [.. items.OfType<JsonObject>()
            .Select(e => e["name"] is JsonValue n && n.TryGetValue<string>(out var name) && e["formula"] is JsonValue f && f.TryGetValue<string>(out var formula) && name.Length > 0
                ? new NamedExpression(name, formula) : null)
            .OfType<NamedExpression>()
            .DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The plot layouts; view state, so entries that cannot be read are left out rather than refused.</summary>
    private static ImmutableDictionary<string, PlotLayout> ReadPlotLayouts(JsonObject root)
    {
        var layouts = ImmutableDictionary.CreateBuilder<string, PlotLayout>(StringComparer.OrdinalIgnoreCase);
        if (root["plotLayouts"] is not JsonObject plots)
        {
            return layouts.ToImmutable();
        }

        foreach (var (profile, node) in plots)
        {
            if (node is not JsonObject layout || layout["vectors"] is not JsonArray vectors)
            {
                continue;
            }

            var plot = layout["plot"] is JsonValue p && p.TryGetValue<string>(out var plotName) ? plotName : null;
            var logX = layout["logX"] is JsonValue l && l.TryGetValue<bool>(out var log) && log;
            layouts[profile] = new PlotLayout(plot, Strings(vectors), logX)
            {
                Expressions = layout["expressions"] is JsonArray expressions ? Strings(expressions) : [],
                StackedAxes = layout["stacked"] is not JsonValue s || !s.TryGetValue<bool>(out var stacked) || stacked,
                Nyquist = layout["nyquist"] is JsonValue n && n.TryGetValue<bool>(out var nyquist) && nyquist,
                Spectrum = layout["spectrum"] is JsonObject spectrum
                    ? new SpectrumLayout(Text(spectrum["window"]) ?? "", Value(spectrum["start"]), Value(spectrum["stop"]), Value(spectrum["fundamental"]))
                    : null,
            };
        }

        return layouts.ToImmutable();

        static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        static double? Value(JsonNode? node) => Text(node) is { } text && EngineeringNotation.TryParseNumber(text, out var number, out _) ? number : null;

        static ImmutableArray<string> Strings(JsonArray items) => [.. items.Select(Text).OfType<string>()];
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
                WriteFrequencies(writer, ac.Sweep, ac.Points, ac.Start, ac.Stop, ac.Frequencies);
                break;
            case Noise noise:
                writer.WriteString("type", "noise");
                writer.WriteString("output", noise.Output);
                writer.WriteString("source", noise.Source);
                WriteFrequencies(writer, noise.Sweep, noise.Points, noise.Start, noise.Stop, noise.Frequencies);
                break;
            case TransferFunction tf:
                writer.WriteString("type", "tf");
                writer.WriteString("output", tf.Output);
                writer.WriteString("source", tf.Source);
                break;
            case SParameters sp:
                writer.WriteString("type", "sp");
                WriteFrequencies(writer, sp.Sweep, sp.Points, sp.Start, sp.Stop, []);
                if (sp.Noise)
                {
                    writer.WriteBoolean("noise", true);
                }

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

                if (tran.Startup)
                {
                    writer.WriteBoolean("startup", true);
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

        // Written only when used, so files from before sweeps and measurements re-save unchanged.
        if (!profile.Sweeps.IsEmpty)
        {
            writer.WriteStartArray("sweeps");
            foreach (var sweep in profile.Sweeps)
            {
                WriteSweep(writer, sweep);
            }

            writer.WriteEndArray();
        }

        if (!profile.Measurements.IsEmpty)
        {
            writer.WriteStartArray("measurements");
            foreach (var measurement in profile.Measurements)
            {
                WriteMeasurement(writer, measurement);
            }

            writer.WriteEndArray();
        }

        if (profile.Tolerance is { } tolerance)
        {
            WriteTolerance(writer, tolerance);
        }

        if (profile.Optimization is { } optimization)
        {
            WriteOptimization(writer, optimization);
        }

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
            "ac" when IsList(analysisJson) => Ac.List(Frequencies(analysisJson, analysisPath)),
            "ac" => new Ac(
                JsonFile.ParseEnum(JsonFile.RequireString(analysisJson, "sweep", analysisPath), Sweeps, $"{analysisPath}.sweep"),
                JsonFile.RequireInt(analysisJson, "points", analysisPath),
                new Frequency(Number(analysisJson, "start", analysisPath)),
                new Frequency(Number(analysisJson, "stop", analysisPath))),
            "noise" when IsList(analysisJson) => Noise.List(
                JsonFile.RequireString(analysisJson, "output", analysisPath),
                JsonFile.RequireString(analysisJson, "source", analysisPath),
                Frequencies(analysisJson, analysisPath)),
            "noise" => new Noise(
                JsonFile.RequireString(analysisJson, "output", analysisPath),
                JsonFile.RequireString(analysisJson, "source", analysisPath),
                JsonFile.ParseEnum(JsonFile.RequireString(analysisJson, "sweep", analysisPath), Sweeps, $"{analysisPath}.sweep"),
                JsonFile.RequireInt(analysisJson, "points", analysisPath),
                new Frequency(Number(analysisJson, "start", analysisPath)),
                new Frequency(Number(analysisJson, "stop", analysisPath))),
            "tf" => new TransferFunction(
                JsonFile.RequireString(analysisJson, "output", analysisPath),
                JsonFile.RequireString(analysisJson, "source", analysisPath)),
            "sp" => new SParameters(
                JsonFile.ParseEnum(JsonFile.RequireString(analysisJson, "sweep", analysisPath), Sweeps, $"{analysisPath}.sweep"),
                JsonFile.RequireInt(analysisJson, "points", analysisPath),
                new Frequency(Number(analysisJson, "start", analysisPath)),
                new Frequency(Number(analysisJson, "stop", analysisPath)),
                JsonFile.OptionalBool(analysisJson, "noise", analysisPath)),
            "tran" => new Tran(
                new Time(Number(analysisJson, "stop", analysisPath)),
                OptionalTime(analysisJson, "step", analysisPath),
                OptionalTime(analysisJson, "start", analysisPath),
                OptionalTime(analysisJson, "maxStep", analysisPath),
                JsonFile.OptionalBool(analysisJson, "uic", analysisPath),
                JsonFile.OptionalBool(analysisJson, "startup", analysisPath)),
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

        var sweeps = ImmutableArray.CreateBuilder<ParameterSweep>();
        foreach (var (sweep, sweepPath) in JsonFile.Objects(json, "sweeps", path))
        {
            sweeps.Add(ReadSweep(sweep, sweepPath));
        }

        return new SimulationProfile(name, analysis)
        {
            Options = options.ToImmutable(),
            Saves = saves.ToImmutable(),
            Sweeps = sweeps.ToImmutable(),
            Measurements = [.. JsonFile.Objects(json, "measurements", path).Select(m => ReadMeasurement(m.Item, m.Path))],
            Tolerance = json["tolerance"] is JsonObject tolerance ? ReadTolerance(tolerance, $"{path}.tolerance") : null,
            Optimization = json["optimization"] is JsonObject optimization ? ReadOptimization(optimization, $"{path}.optimization") : null,
            CompressWaveforms = JsonFile.OptionalBool(json, "compressWaveforms", path),
        };
    }

    private static readonly Dictionary<string, ToleranceMode> ToleranceModes = new(StringComparer.Ordinal)
    {
        ["monteCarlo"] = ToleranceMode.MonteCarlo,
        ["worstCase"] = ToleranceMode.WorstCase,
    };

    private static readonly Dictionary<string, ToleranceDistribution> ToleranceDistributions = new(StringComparer.Ordinal)
    {
        ["uniform"] = ToleranceDistribution.Uniform,
        ["normal"] = ToleranceDistribution.Normal,
    };

    /// <summary>All settings, whatever the mode, so that switching modes does not lose them. Percentages; one left out is exact.</summary>
    private static void WriteTolerance(Utf8JsonWriter writer, ToleranceSettings tolerance)
    {
        writer.WriteStartObject("tolerance");
        writer.WriteString("mode", ToleranceModes.Single(m => m.Value == tolerance.Mode).Key);
        writer.WriteNumber("runs", tolerance.Runs);
        writer.WriteNumber("seed", tolerance.Seed);
        writer.WriteString("distribution", ToleranceDistributions.Single(d => d.Value == tolerance.Distribution).Key);
        foreach (var (name, percent) in new[] { ("resistors", tolerance.Resistors), ("capacitors", tolerance.Capacitors), ("inductors", tolerance.Inductors) })
        {
            if (percent is { } value)
            {
                writer.WriteString(name, Spice(value));
            }
        }

        writer.WriteEndObject();
    }

    private static ToleranceSettings ReadTolerance(JsonObject json, string path) =>
        new(JsonFile.ParseEnum(JsonFile.RequireString(json, "mode", path), ToleranceModes, $"{path}.mode"))
        {
            Runs = JsonFile.RequireInt(json, "runs", path),
            Seed = JsonFile.RequireInt(json, "seed", path),
            Distribution = JsonFile.ParseEnum(JsonFile.RequireString(json, "distribution", path), ToleranceDistributions, $"{path}.distribution"),
            Resistors = json["resistors"] is null ? null : Number(json, "resistors", path),
            Capacitors = json["capacitors"] is null ? null : Number(json, "capacitors", path),
            Inductors = json["inductors"] is null ? null : Number(json, "inductors", path),
        };

    private static readonly Dictionary<string, PreferredValues> Preferred = new(StringComparer.Ordinal)
    {
        ["any"] = PreferredValues.Any,
        ["E6"] = PreferredValues.E6,
        ["E12"] = PreferredValues.E12,
        ["E24"] = PreferredValues.E24,
        ["E96"] = PreferredValues.E96,
    };

    private static readonly Dictionary<string, GoalQuantity> GoalQuantities = new(StringComparer.Ordinal)
    {
        ["measurement"] = GoalQuantity.Measurement,
        ["upperCutoff"] = GoalQuantity.UpperCutoff,
        ["lowerCutoff"] = GoalQuantity.LowerCutoff,
        ["gainAt"] = GoalQuantity.GainAt,
        ["peakGain"] = GoalQuantity.PeakGain,
        ["unityGain"] = GoalQuantity.UnityGain,
        ["phaseMargin"] = GoalQuantity.PhaseMargin,
        ["gainMargin"] = GoalQuantity.GainMargin,
    };

    private static readonly Dictionary<string, GoalComparison> GoalComparisons = new(StringComparer.Ordinal)
    {
        ["equal"] = GoalComparison.Equal,
        ["atMost"] = GoalComparison.AtMost,
        ["atLeast"] = GoalComparison.AtLeast,
    };

    private static void WriteOptimization(Utf8JsonWriter writer, OptimizationSettings optimization)
    {
        writer.WriteStartObject("optimization");
        writer.WriteStartArray("variables");
        foreach (var variable in optimization.Variables)
        {
            writer.WriteStartObject();
            writer.WriteString("name", variable.Name);
            WriteOptional(writer, "min", variable.Min);
            WriteOptional(writer, "max", variable.Max);
            writer.WriteString("values", Preferred.Single(p => p.Value == variable.Values).Key);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("goals");
        foreach (var goal in optimization.Goals)
        {
            writer.WriteStartObject();
            writer.WriteString("quantity", GoalQuantities.Single(q => q.Value == goal.Quantity).Key);
            writer.WriteString("of", goal.Of);
            WriteOptional(writer, "at", goal.At);
            writer.WriteString("comparison", GoalComparisons.Single(c => c.Value == goal.Comparison).Key);
            writer.WriteString("target", Spice(goal.Target));
            writer.WriteString("within", Spice(goal.Within));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteNumber("maxSimulations", optimization.MaxSimulations);
        writer.WriteEndObject();
    }

    private static OptimizationSettings ReadOptimization(JsonObject json, string path) => new()
    {
        Variables = [.. JsonFile.Objects(json, "variables", path).Select(v => new OptimizationVariable(
            JsonFile.RequireString(v.Item, "name", v.Path),
            v.Item["min"] is null ? null : Number(v.Item, "min", v.Path),
            v.Item["max"] is null ? null : Number(v.Item, "max", v.Path),
            JsonFile.ParseEnum(JsonFile.RequireString(v.Item, "values", v.Path), Preferred, $"{v.Path}.values")))],
        Goals = [.. JsonFile.Objects(json, "goals", path).Select(g => new OptimizationGoal(
            JsonFile.ParseEnum(JsonFile.RequireString(g.Item, "quantity", g.Path), GoalQuantities, $"{g.Path}.quantity"),
            JsonFile.RequireString(g.Item, "of", g.Path),
            JsonFile.ParseEnum(JsonFile.RequireString(g.Item, "comparison", g.Path), GoalComparisons, $"{g.Path}.comparison"),
            Number(g.Item, "target", g.Path))
        {
            At = g.Item["at"] is null ? null : Number(g.Item, "at", g.Path),
            Within = Number(g.Item, "within", g.Path),
        })],
        MaxSimulations = JsonFile.RequireInt(json, "maxSimulations", path),
    };

    private static readonly Dictionary<string, SweepTargetKind> SweepTargets = new(StringComparer.Ordinal)
    {
        ["param"] = SweepTargetKind.Parameter,
        ["source"] = SweepTargetKind.Source,
    };

    private static readonly Dictionary<string, SweepSpacing> SweepSpacings = new(StringComparer.Ordinal)
    {
        ["lin"] = SweepSpacing.Linear,
        ["dec"] = SweepSpacing.Decade,
        ["oct"] = SweepSpacing.Octave,
        ["list"] = SweepSpacing.List,
    };

    private static void WriteFrequencies(Utf8JsonWriter writer, AcSweepType sweep, int points, Frequency start, Frequency stop, IEnumerable<Frequency> list)
    {
        writer.WriteString("sweep", Sweeps.Single(s => s.Value == sweep).Key);
        if (sweep == AcSweepType.List)
        {
            writer.WriteStartArray("frequencies");
            foreach (var frequency in list)
            {
                writer.WriteStringValue(Spice(frequency.Value));
            }

            writer.WriteEndArray();
            return;
        }

        writer.WriteNumber("points", points);
        writer.WriteString("start", Spice(start.Value));
        writer.WriteString("stop", Spice(stop.Value));
    }

    private static bool IsList(JsonObject analysis) => analysis["sweep"] is JsonValue value && value.TryGetValue<string>(out var sweep) && Sweeps.GetValueOrDefault(sweep) == AcSweepType.List;

    private static IEnumerable<Frequency> Frequencies(JsonObject json, string path) =>
        Strings(json, "frequencies", path, "A frequency").Select((v, i) => new Frequency(ParseNumber(v, $"{path}.frequencies[{i}]")));

    private static void WriteSweep(Utf8JsonWriter writer, ParameterSweep sweep)
    {
        writer.WriteStartObject();
        writer.WriteString(SweepTargets.Single(t => t.Value == sweep.Kind).Key, sweep.Target);
        writer.WriteString("spacing", SweepSpacings.Single(s => s.Value == sweep.Spacing).Key);
        switch (sweep.Spacing)
        {
            case SweepSpacing.List:
                writer.WriteStartArray("values");
                foreach (var value in sweep.Values)
                {
                    writer.WriteStringValue(Spice(value));
                }

                writer.WriteEndArray();
                break;
            case SweepSpacing.Linear:
                writer.WriteString("start", Spice(sweep.Start));
                writer.WriteString("stop", Spice(sweep.Stop));
                writer.WriteString("increment", Spice(sweep.Increment));
                break;
            default:
                writer.WriteString("start", Spice(sweep.Start));
                writer.WriteString("stop", Spice(sweep.Stop));
                writer.WriteNumber("points", sweep.PointsPerInterval);
                break;
        }

        writer.WriteEndObject();
    }

    private static ParameterSweep ReadSweep(JsonObject json, string path)
    {
        var targets = SweepTargets.Where(t => json.ContainsKey(t.Key)).ToList();
        if (targets.Count != 1)
        {
            throw new InvalidFileException("A sweep needs exactly one of 'param' or 'source'.", path);
        }

        var (key, kind) = targets[0];
        var target = JsonFile.RequireString(json, key, path);
        var spacing = JsonFile.ParseEnum(JsonFile.RequireString(json, "spacing", path), SweepSpacings, $"{path}.spacing");
        return spacing switch
        {
            SweepSpacing.List => ParameterSweep.List(kind, target, Strings(json, "values", path, "A sweep value").Select((v, i) => ParseNumber(v, $"{path}.values[{i}]"))),
            SweepSpacing.Linear => ParameterSweep.Linear(kind, target, Number(json, "start", path), Number(json, "stop", path), Number(json, "increment", path)),
            _ => ParameterSweep.Logarithmic(kind, target, spacing, Number(json, "start", path), Number(json, "stop", path), JsonFile.RequireInt(json, "points", path)),
        };
    }

    private static readonly Dictionary<string, RangeStatistic> Statistics = new(StringComparer.Ordinal)
    {
        ["avg"] = RangeStatistic.Average,
        ["rms"] = RangeStatistic.Rms,
        ["min"] = RangeStatistic.Min,
        ["max"] = RangeStatistic.Max,
        ["pp"] = RangeStatistic.PeakToPeak,
        ["integ"] = RangeStatistic.Integral,
    };

    private static readonly Dictionary<string, CrossingEdge> Edges = new(StringComparer.Ordinal)
    {
        ["rise"] = CrossingEdge.Rise,
        ["fall"] = CrossingEdge.Fall,
        ["cross"] = CrossingEdge.Cross,
    };

    private static void WriteMeasurement(Utf8JsonWriter writer, Measurement measurement)
    {
        writer.WriteStartObject();
        writer.WriteString("name", measurement.Name);
        switch (measurement)
        {
            case RangeMeasurement range:
                writer.WriteString("type", Statistics.Single(s => s.Value == range.Statistic).Key);
                writer.WriteString("vector", range.Vector);
                WriteOptional(writer, "from", range.From);
                WriteOptional(writer, "to", range.To);
                break;
            case ValueAtMeasurement at:
                writer.WriteString("type", "find");
                writer.WriteString("vector", at.Vector);
                WriteOptional(writer, "at", at.At);
                break;
            case ValueWhenMeasurement valueWhen:
                writer.WriteString("type", "find");
                writer.WriteString("vector", valueWhen.Vector);
                WriteCrossing(writer, "when", valueWhen.When);
                break;
            case IntervalMeasurement interval:
                writer.WriteString("type", "interval");
                WriteCrossing(writer, "trig", interval.Trigger);
                WriteCrossing(writer, "targ", interval.Target);
                break;
            default:
                throw new NotSupportedException($"Cannot save measurement {measurement.GetType().Name}.");
        }

        writer.WriteEndObject();
    }

    private static void WriteCrossing(Utf8JsonWriter writer, string name, Crossing crossing)
    {
        writer.WriteStartObject(name);
        writer.WriteString("vector", crossing.Vector);
        writer.WriteString("level", Spice(crossing.Level));
        writer.WriteString("edge", Edges.Single(e => e.Value == crossing.Edge).Key);
        if (crossing.Occurrence is { } occurrence)
        {
            writer.WriteNumber("occurrence", occurrence);
        }
        else
        {
            writer.WriteString("occurrence", "last");
        }

        writer.WriteEndObject();
    }

    private static Measurement ReadMeasurement(JsonObject json, string path)
    {
        var name = JsonFile.RequireString(json, "name", path);
        var type = JsonFile.RequireString(json, "type", path);
        if (Statistics.TryGetValue(type, out var statistic))
        {
            return new RangeMeasurement(name, statistic, JsonFile.RequireString(json, "vector", path), OptionalNumber(json, "from", path), OptionalNumber(json, "to", path));
        }

        return type switch
        {
            "find" when json.ContainsKey("when") && json.ContainsKey("at") => throw new InvalidFileException("A 'find' measurement has either 'at' or 'when', not both.", path),
            "find" when json["when"] is not null => new ValueWhenMeasurement(name, JsonFile.RequireString(json, "vector", path), ReadCrossing(json, "when", path)),
            "find" => new ValueAtMeasurement(name, JsonFile.RequireString(json, "vector", path), OptionalNumber(json, "at", path)),
            "interval" => new IntervalMeasurement(name, ReadCrossing(json, "trig", path), ReadCrossing(json, "targ", path)),
            _ => throw new InvalidFileException($"'{type}' is not a known measurement type.", $"{path}.type"),
        };
    }

    private static Crossing ReadCrossing(JsonObject json, string name, string path)
    {
        var itemPath = $"{path}.{name}";
        var crossing = json[name] as JsonObject ?? throw new InvalidFileException($"'{name}' must be an object.", itemPath);
        int? occurrence = crossing["occurrence"] switch
        {
            null => 1,
            JsonValue v when v.TryGetValue<string>(out var text) && text == "last" => null,
            JsonValue v when v.TryGetValue<int>(out var n) => n,
            _ => throw new InvalidFileException("'occurrence' must be a whole number or \"last\".", $"{itemPath}.occurrence"),
        };
        return new Crossing(
            JsonFile.RequireString(crossing, "vector", itemPath),
            Number(crossing, "level", itemPath),
            JsonFile.ParseEnum(JsonFile.RequireString(crossing, "edge", itemPath), Edges, $"{itemPath}.edge"),
            occurrence);
    }

    private static double? OptionalNumber(JsonObject obj, string name, string path) =>
        obj[name] is null ? null : Number(obj, name, path);

    /// <summary>An optional array of strings; absent is empty.</summary>
    private static ImmutableArray<string> Strings(JsonObject json, string name, string path, string what)
    {
        switch (json[name])
        {
            case null:
                return [];
            case JsonArray array:
                var items = ImmutableArray.CreateBuilder<string>(array.Count);
                for (var i = 0; i < array.Count; i++)
                {
                    items.Add(array[i] is JsonValue v && v.TryGetValue<string>(out var text)
                        ? text
                        : throw new InvalidFileException($"{what} must be a string.", $"{path}.{name}[{i}]"));
                }

                return items.MoveToImmutable();
            default:
                throw new InvalidFileException($"'{name}' must be an array.", $"{path}.{name}");
        }
    }

    private static string Spice(double value) => EngineeringNotation.FormatSpice(value);

    private static void WriteOptional(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } v)
        {
            writer.WriteString(name, Spice(v));
        }
    }

    private static double Number(JsonObject obj, string name, string path) =>
        ParseNumber(JsonFile.RequireString(obj, name, path), $"{path}.{name}");

    private static double ParseNumber(string text, string path) =>
        EngineeringNotation.TryParseNumber(text, out var number, out var diagnostic)
            ? number
            : throw new InvalidFileException($"'{text}' is not a number: {diagnostic!.Message}", path);

    private static Time? OptionalTime(JsonObject obj, string name, string path) =>
        obj[name] is null ? null : new Time(Number(obj, name, path));
}
