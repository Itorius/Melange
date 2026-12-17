using Melange.Library.Basic;
using Melange.Library.Symbols;

namespace Melange.Library.Sources;

/// <summary>The built-in <c>melange-basic</c> parts, all known at once.</summary>
public sealed class BasicLibrarySource : ILibrarySource
{
    public static BasicLibrarySource Instance { get; } = new();

    private BasicLibrarySource()
    {
        ImmediateParts = [.. BasicLibrary.All.Select(d => new PartInfo(Id, d.Name, d.Description, d.Kind == ComponentKind.Ground ? "Ground" : "Basic"))];
    }

    public string Id => BasicLibrary.SourceId;

    public string DisplayName => "Melange";

    public IReadOnlyList<PartInfo>? ImmediateParts { get; }

    public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    public ComponentDefinition? LoadDefinition(string name) => BasicLibrary.Find(name);

    public SymbolDefinition? LoadSymbol(string name) => BasicSymbols.Find(name);
}
