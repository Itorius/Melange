using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Melange.Simulation;

/// <summary>
/// The folder of one run, under <c>&lt;project&gt;/.melange/runs/</c>: the netlist, the
/// simulator's outputs and <c>run.json</c> (docs/architecture/05-simulators.md, "Run folders").
/// </summary>
public sealed class RunFolder
{
    public const string RunInfoFile = "run.json";

    // Created with CreateNew, so two runs started in the same second cannot share a folder.
    private const string ClaimFile = ".run";

    private RunFolder(string path) => Path = path;

    public string Path { get; }

    /// <summary>
    /// Creates <c>&lt;projectFolder&gt;/.melange/runs/&lt;time&gt;_&lt;profile&gt;_&lt;simulator&gt;</c>,
    /// adding a suffix if that folder already exists.
    /// </summary>
    /// <param name="projectFolder">The project's folder.</param>
    /// <param name="profileName">The profile that runs.</param>
    /// <param name="simulatorId">The simulator.</param>
    /// <param name="now">When the run starts.</param>
    /// <param name="kind">The folder in <c>.melange</c>; runs that are not for the user go elsewhere, as deep, so that relative paths in the netlist work the same.</param>
    public static RunFolder Create(string projectFolder, string profileName, string simulatorId, DateTimeOffset now, string kind = "runs")
    {
        ArgumentNullException.ThrowIfNull(projectFolder);
        ArgumentNullException.ThrowIfNull(profileName);
        ArgumentNullException.ThrowIfNull(simulatorId);

        var runs = System.IO.Path.Combine(projectFolder, ".melange", kind);
        var name = $"{now.UtcDateTime.ToString("yyyy-MM-dd'T'HH-mm-ss", CultureInfo.InvariantCulture)}_{Slug(profileName)}_{Slug(simulatorId)}";
        for (var n = 1; ; n++)
        {
            var path = System.IO.Path.Combine(runs, n == 1 ? name : $"{name}_{n}");
            Directory.CreateDirectory(path);
            try
            {
                using (new FileStream(System.IO.Path.Combine(path, ClaimFile), FileMode.CreateNew))
                {
                }

                return new RunFolder(path);
            }
            catch (IOException) when (System.IO.File.Exists(System.IO.Path.Combine(path, ClaimFile)))
            {
                // Taken by another run; try the next name.
            }
        }
    }

    /// <summary>An existing folder, for example one created by a test.</summary>
    public static RunFolder Open(string path) =>
        Directory.Exists(path) ? new RunFolder(System.IO.Path.GetFullPath(path)) : throw new DirectoryNotFoundException(path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>Writes <c>run.json</c>: what ran, on which simulator, and how it ended.</summary>
    public void WriteRunInfo(SimulationRequest request, DateTimeOffset started, RunOutcome outcome, ResultFiles files)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(files);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, IndentSize = 2, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", "melange.run");
            writer.WriteNumber("version", 1);
            writer.WriteStartObject("simulator");
            writer.WriteString("id", request.Installation.SimulatorId);
            writer.WriteString("version", request.Installation.Version);
            writer.WriteString("executable", request.Installation.Executable);
            writer.WriteEndObject();
            writer.WriteString("profile", request.ProfileName);
            writer.WriteString("snapshotHash", request.Options.SnapshotHash);
            writer.WriteString("started", started.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteNumber("durationSeconds", Math.Round(outcome.Duration.TotalSeconds, 3));
            writer.WriteString("outcome", outcome.Status.ToString().ToLowerInvariant());
            if (outcome.ExitCode is { } exitCode)
            {
                writer.WriteNumber("exitCode", exitCode);
            }

            writer.WriteString("message", outcome.Message);
            writer.WriteString("netlist", Relative(files.Netlist));
            writer.WriteString("log", files.Log is null ? null : Relative(files.Log));
            writer.WriteStartArray("raw");
            foreach (var raw in files.Raw)
            {
                writer.WriteStringValue(Relative(raw));
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        System.IO.File.WriteAllText(File(RunInfoFile), Encoding.UTF8.GetString(stream.ToArray()) + "\n");
    }

    /// <summary>Reads <c>run.json</c>; null when it is missing or cannot be read (a run that never finished, or a newer format).</summary>
    public RunInfo? ReadRunInfo()
    {
        try
        {
            using var document = JsonDocument.Parse(System.IO.File.ReadAllBytes(File(RunInfoFile)));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || String(root, "format") != "melange.run" || !root.TryGetProperty("version", out var version) || version.GetInt32() != 1)
            {
                return null;
            }

            var simulator = root.TryGetProperty("simulator", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
            return new RunInfo(
                Path,
                String(root, "profile") ?? "",
                simulator.ValueKind == JsonValueKind.Object ? String(simulator, "id") ?? "" : "",
                simulator.ValueKind == JsonValueKind.Object ? String(simulator, "version") : null,
                DateTimeOffset.Parse(String(root, "started") ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                TimeSpan.FromSeconds(root.TryGetProperty("durationSeconds", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0),
                Enum.TryParse<RunStatus>(String(root, "outcome"), ignoreCase: true, out var status) ? status : RunStatus.Failed,
                String(root, "message"),
                String(root, "snapshotHash"),
                String(root, "netlist") is { } netlist ? Absolute(netlist) : null,
                root.TryGetProperty("raw", out var raw) && raw.ValueKind == JsonValueKind.Array
                    ? [.. raw.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String).Select(r => Absolute(r.GetString()!))]
                    : [],
                String(root, "log") is { } log ? Absolute(log) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Bytes taken by every file in the folder.</summary>
    public long SizeInBytes()
    {
        try
        {
            return new DirectoryInfo(Path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private string Absolute(string relative) => System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));

    private string Relative(string file) => System.IO.Path.GetRelativePath(Path, file).Replace('\\', '/');

    private static string Slug(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text.Trim().ToLowerInvariant())
        {
            builder.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        }

        var slug = builder.ToString().Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal))
        {
            slug = slug.Replace("--", "-", StringComparison.Ordinal);
        }

        return slug.Length == 0 ? "run" : slug[..Math.Min(slug.Length, 40)];
    }
}

/// <summary>What <c>run.json</c> says about a finished run.</summary>
/// <param name="Folder">The run folder.</param>
/// <param name="Profile">The profile that ran.</param>
/// <param name="SimulatorId">The simulator, such as <c>ltspice</c>.</param>
/// <param name="SimulatorVersion">Its version, when known.</param>
/// <param name="Started">When the run started.</param>
/// <param name="Duration">How long it took.</param>
/// <param name="Status">How it ended.</param>
/// <param name="Message">Why it failed, or other notes from the simulator.</param>
/// <param name="SnapshotHash">Identifies the netlist that ran.</param>
/// <param name="Netlist">The netlist file, when recorded.</param>
/// <param name="Raw">The result files.</param>
/// <param name="Log">The simulator's log file, when it wrote one.</param>
public sealed record RunInfo(
    string Folder,
    string Profile,
    string SimulatorId,
    string? SimulatorVersion,
    DateTimeOffset Started,
    TimeSpan Duration,
    RunStatus Status,
    string? Message,
    string? SnapshotHash,
    string? Netlist,
    IReadOnlyList<string> Raw,
    string? Log = null);
