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
    public static RunFolder Create(string projectFolder, string profileName, string simulatorId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(projectFolder);
        ArgumentNullException.ThrowIfNull(profileName);
        ArgumentNullException.ThrowIfNull(simulatorId);

        var runs = System.IO.Path.Combine(projectFolder, ".melange", "runs");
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
