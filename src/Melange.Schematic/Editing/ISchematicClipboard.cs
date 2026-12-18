namespace Melange.Schematic.Editing;

/// <summary>Where copied schematic objects go. The app puts them on the system clipboard as schematic JSON.</summary>
public interface ISchematicClipboard
{
    Task SetAsync(IReadOnlyList<SheetObject> objects);

    /// <summary>The objects on the clipboard, or null when it holds no schematic objects.</summary>
    Task<IReadOnlyList<SheetObject>?> GetAsync();
}

/// <summary>A clipboard inside this process, for tests and until the app provides the system one.</summary>
public sealed class MemoryClipboard : ISchematicClipboard
{
    private IReadOnlyList<SheetObject>? _objects;

    public Task SetAsync(IReadOnlyList<SheetObject> objects)
    {
        ArgumentNullException.ThrowIfNull(objects);
        _objects = [.. objects];
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SheetObject>?> GetAsync() => Task.FromResult(_objects);
}
