using System.Text.Json.Nodes;
using Melange.IO.Json;

namespace Melange.IO;

/// <summary>Checks a file's <c>format</c> and <c>version</c> and upgrades older versions.</summary>
internal static class FileHeader
{
    /// <summary>Returns true when the file is newer than this version of Melange knows (it should open read-only).</summary>
    public static bool CheckAndUpgrade(JsonObject root, string format, int currentVersion, MigrationChain migrations)
    {
        var actual = JsonFile.RequireString(root, "format", "$");
        if (actual != format)
        {
            throw new InvalidFileException($"Expected a '{format}' file but this is '{actual}'.", "$.format");
        }

        var version = JsonFile.RequireInt(root, "version", "$");
        if (version < 1)
        {
            throw new InvalidFileException($"Version {version} is not valid.", "$.version");
        }

        if (version > currentVersion)
        {
            return true;
        }

        migrations.Upgrade(root, format, version, currentVersion);
        return false;
    }
}
