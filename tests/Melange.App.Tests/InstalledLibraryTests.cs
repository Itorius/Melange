using System.Runtime.CompilerServices;
using Melange.App.Views;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.Symbols;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

public sealed class InstalledLibraryTests
{
    /// <summary>A library like LTspice's: parts arrive from a scan.</summary>
    private sealed class FakeLibrary : ILibrarySource
    {
        public string Id => "fake";

        public string DisplayName => "Fake";

        public IReadOnlyList<PartInfo>? ImmediateParts => null;

        public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return [new PartInfo("fake", "opamp", "Ideal op-amp")];
        }

        public ComponentDefinition? LoadDefinition(string name) =>
            new("fake", name, "X", [new("1", GridPoint.Origin)], [], "{name} {nodes}");

        public SymbolDefinition? LoadSymbol(string name) =>
            new("fake", name, [new("1", GridPoint.Origin)], [new SymbolRect(new GridPoint(-16, -16), new GridPoint(16, 16))]);
    }

    [Fact]
    public Task An_installed_library_adds_parts_and_models() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();

        await window.AddLibraryAsync(new FakeLibrary(), type => type == "NPN" ? ["2N2222", "2N3904"] : []);
        window.Settle();

        window.LibraryPane.Query = "op-amp";
        var part = Assert.Single(window.LibraryPane.Parts);
        Assert.Equal("Fake", part.SourceName);

        var editor = window.Editor;
        var q1 = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:npn"), "Q1", GridPoint.Origin);
        editor.Apply(new AddObjects(editor.Sheet!.Id, [q1]));
        editor.Selection = new HashSet<ObjectId> { q1.Id };

        Assert.Equal(["NPN", "2N2222", "2N3904"], window.Inspector.Parameters.Single(p => p.IsModel).ModelChoices);
        window.Close();
    });
}
