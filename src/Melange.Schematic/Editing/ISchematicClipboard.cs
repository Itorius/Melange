using Melange.Core;

namespace Melange.Schematic.Editing;

/// <summary>Copied objects of a sheet, with the couplings between the inductors among them.</summary>
public sealed record SchematicClip(IReadOnlyList<SheetObject> Objects, IReadOnlyList<InductorCoupling> Couplings)
{
    /// <summary>What a copy of these objects takes along.</summary>
    public static SchematicClip Of(Sheet sheet, IEnumerable<ObjectId> ids)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        List<SheetObject> objects = [.. ids.Select(id => sheet.Objects[id])];
        var others = sheet.Couplings.SelectMany(c => c.Inductors).Except(objects.Select(o => o.Id)).ToHashSet();
        return new(objects, [.. sheet.Couplings.Select(c => c.Without(others)).OfType<InductorCoupling>()]);
    }
}

/// <summary>Where copied schematic objects go. The app puts them on the system clipboard as schematic JSON.</summary>
public interface ISchematicClipboard
{
    Task SetAsync(SchematicClip clip);

    /// <summary>The objects on the clipboard, or null when it holds no schematic objects.</summary>
    Task<SchematicClip?> GetAsync();
}

/// <summary>A clipboard inside this process, for tests and until the app provides the system one.</summary>
public sealed class MemoryClipboard : ISchematicClipboard
{
    private SchematicClip? _clip;

    public Task SetAsync(SchematicClip clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        _clip = clip;
        return Task.CompletedTask;
    }

    public Task<SchematicClip?> GetAsync() => Task.FromResult(_clip);
}
