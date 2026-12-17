using System.Text.Json;
using System.Text.Json.Serialization;

namespace Melange.Application.Settings;

/// <summary>What <see cref="SettingsStore.Load"/> found.</summary>
/// <param name="Settings">The settings; the defaults when the file is missing or unreadable.</param>
/// <param name="Warning">Why the file was not used, for the user; null when it was, or did not exist.</param>
public sealed record SettingsLoadResult(UserSettings Settings, string? Warning);

/// <summary>
/// Reads and writes <see cref="UserSettings"/> as JSON in the user's config folder. A missing or
/// corrupt file never stops the app: it starts with the defaults, and a corrupt file is kept next
/// to the new one as <c>settings.json.bad</c>.
/// </summary>
public sealed class SettingsStore(string path)
{
    public const string FileName = "settings.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Path { get; } = path ?? throw new ArgumentNullException(nameof(path));

    /// <summary>
    /// The settings file for this user: %APPDATA%\Melange on Windows, ~/Library/Application
    /// Support/Melange on macOS, $XDG_CONFIG_HOME/melange (or ~/.config/melange) on Linux.
    /// </summary>
    public static string DefaultPath()
    {
        string folder;
        if (OperatingSystem.IsWindows())
        {
            folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Melange");
        }
        else if (OperatingSystem.IsMacOS())
        {
            folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Melange");
        }
        else
        {
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(config))
            {
                config = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            }

            folder = System.IO.Path.Combine(config, "melange");
        }

        return System.IO.Path.Combine(folder, FileName);
    }

    public SettingsLoadResult Load()
    {
        string json;
        try
        {
            if (!File.Exists(Path))
            {
                return new SettingsLoadResult(new UserSettings(), null);
            }

            json = File.ReadAllText(Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new SettingsLoadResult(new UserSettings(), $"Could not read settings ({e.Message}); using the defaults.");
        }

        try
        {
            var settings = JsonSerializer.Deserialize<UserSettings>(json, Options) ?? throw new JsonException("The file is empty.");
            return new SettingsLoadResult(settings.Normalize(), null);
        }
        catch (JsonException e)
        {
            var backup = Path + ".bad";
            try
            {
                File.Copy(Path, backup, overwrite: true);
            }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
            {
                backup = "(could not keep a copy)";
            }

            return new SettingsLoadResult(new UserSettings(), $"The settings file was damaged ({e.Message}); using the defaults. The old file is at {backup}.");
        }
    }

    /// <summary>Writes the settings atomically: a crash mid-write leaves the previous file.</summary>
    public void Save(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        Directory.CreateDirectory(folder);
        var temp = System.IO.Path.Combine(folder, $".{FileName}.{Environment.ProcessId}.tmp");
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
        File.Move(temp, Path, overwrite: true);
    }
}
