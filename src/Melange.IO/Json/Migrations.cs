using System.Text.Json.Nodes;

namespace Melange.IO.Json;

/// <summary>Upgrades the JSON of one file format from version <see cref="FromVersion"/> to the next.</summary>
public interface IMigration
{
    string Format { get; }

    int FromVersion { get; }

    /// <summary>Changes <paramref name="document"/> in place; the version number is updated by the caller.</summary>
    void Apply(JsonObject document);
}

/// <summary>Runs migrations on the JSON DOM before a file is read (docs/architecture/07-file-formats.md).</summary>
public sealed class MigrationChain(IEnumerable<IMigration> migrations)
{
    private readonly IReadOnlyList<IMigration> _migrations = [.. migrations];

    public static MigrationChain None { get; } = new([]);

    /// <summary>
    /// The upgrades of Melange's own files. Version 2 of a sheet has parameters, version 3 couplings, version 4 buses, and version 2 of a project has models, version 3 parts, version 4 analyses that older versions do not know. Files
    /// from before have them as directives, which <see cref="ProjectStore"/> moves, because that takes all sheets together.
    /// </summary>
    public static MigrationChain Default { get; } = new([new NothingToChange(SheetSerializer.Format, 1), new NothingToChange(SheetSerializer.Format, 2), new NothingToChange(SheetSerializer.Format, 3), new NothingToChange(ProjectSerializer.Format, 1), new NothingToChange(ProjectSerializer.Format, 2), new NothingToChange(ProjectSerializer.Format, 3)]);

    private sealed record NothingToChange(string Format, int FromVersion) : IMigration
    {
        public void Apply(JsonObject document)
        {
        }
    }

    /// <summary>Upgrades <paramref name="document"/> from <paramref name="version"/> to <paramref name="target"/>.</summary>
    public void Upgrade(JsonObject document, string format, int version, int target)
    {
        ArgumentNullException.ThrowIfNull(document);
        for (var v = version; v < target; v++)
        {
            var step = _migrations.SingleOrDefault(m => m.Format == format && m.FromVersion == v)
                ?? throw new InvalidFileException($"There is no upgrade from {format} version {v}.", "$.version");
            step.Apply(document);
            document["version"] = v + 1;
        }
    }
}
