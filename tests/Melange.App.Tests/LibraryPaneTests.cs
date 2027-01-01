using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.Symbols;

namespace Melange.App.Tests;

public sealed class LibraryPaneTests
{
    /// <summary>As many parts as an LTspice installation has, in folders like its.</summary>
    private sealed class BigLibrary : ILibrarySource
    {
        public string Id => "big";

        public string DisplayName => "LTspice";

        public IReadOnlyList<PartInfo>? ImmediateParts { get; } =
        [
            new("big", "res", "A resistor", PartCategories.Passives),
            .. Enumerable.Range(1000, 800).Select(i => new PartInfo("big", $"OpAmps/LT{i}", "Precision op amp", "OpAmps")),
            .. Enumerable.Range(3000, 3000).Select(i => new PartInfo("big", $"PowerProducts/LTC{i}", "Step-down regulator", "PowerProducts")),
            new("big", "Contrib/Wurth/PowerMagnetics/Coupled/WE-DD", "", "Contrib/Wurth/PowerMagnetics/Coupled"),
            new("big", "Contrib/Wurth/Signal/WE-KI", "Inductor", "Contrib/Wurth/Signal"),
            new("big", "loose"),
        ];

        public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ComponentDefinition? LoadDefinition(string name) => new("big", name, "X", [new("1", GridPoint.Origin)], [], "{name} {nodes}");

        public SymbolDefinition? LoadSymbol(string name) =>
            new("big", name, [new("1", GridPoint.Origin)], [new SymbolRect(new GridPoint(-16, -16), new GridPoint(16, 16))]);
    }

    private static LibraryCatalog Library()
    {
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new BigLibrary());
        return catalog;
    }

    private static LibraryCategoryItem Category(LibraryPaneViewModel pane, string name) =>
        pane.Rows.OfType<LibraryCategoryItem>().Single(c => c.Category == name);

    [Fact]
    public void Every_part_is_listed_under_its_category()
    {
        var pane = new LibraryPaneViewModel(new SchematicEditorViewModel(Library()));

        Assert.Equal(pane.Catalog.Parts.Count, pane.Parts.Count);
        Assert.Equal(
            [PartCategories.Passives, PartCategories.Sources, PartCategories.Ground, PartCategories.Semiconductors, PartCategories.FunctionBlocks, PartCategories.Logic, "Contrib/Wurth", "OpAmps", "PowerProducts", PartCategories.Other],
            pane.Rows.OfType<LibraryCategoryItem>().Select(c => c.Category));
        Assert.Equal(["resistor", "capacitor", "inductor", "res"], Category(pane, PartCategories.Passives).Parts.Select(p => p.Title));

        // Basic parts are in view; long lists wait until they are opened.
        Assert.True(Category(pane, PartCategories.Passives).IsExpanded);
        Assert.Equal(3000, Category(pane, "PowerProducts").Parts.Count);
        Assert.False(Category(pane, "PowerProducts").IsExpanded);
        Assert.DoesNotContain(pane.Rows.OfType<LibraryPartItem>(), p => p.Name.StartsWith("PowerProducts/", StringComparison.Ordinal));
        Assert.Equal(["PowerMagnetics / Coupled", "Inductor"], Category(pane, "Contrib/Wurth").Parts.Select(p => p.Detail).Select(d => d.Replace("Signal · ", "", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_category_stays_as_the_user_left_it_after_a_search()
    {
        var pane = new LibraryPaneViewModel(new SchematicEditorViewModel(Library()));
        pane.SetExpanded(Category(pane, "OpAmps"), true);
        pane.SetExpanded(Category(pane, PartCategories.Passives), false);
        Assert.Equal(PartCategories.Passives, Assert.IsType<LibraryCategoryItem>(pane.SelectedRow).Category);
        Assert.False(pane.PlaceSelected());

        // A search opens what it finds, best match first.
        pane.Query = "ltc3456";
        Assert.Equal(2, pane.Rows.Count);
        Assert.Equal("LTC3456", pane.Selected!.Title);
        pane.Query = "res";
        Assert.Equal("res", pane.Selected!.Title);

        pane.Query = "";
        Assert.True(Category(pane, "OpAmps").IsExpanded);
        Assert.False(Category(pane, PartCategories.Passives).IsExpanded);
        Assert.False(Category(pane, "PowerProducts").IsExpanded);
    }

    [Fact]
    public Task Categories_open_and_close_with_mouse_and_keyboard() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Editor.Library.Add(new BigLibrary());
        window.Show();
        window.Workbench.Show(WorkbenchIds.Library);
        window.Settle();
        var pane = window.LibraryPane;
        var list = window.Named<ListBox>("PartList");
        Save("library-categories");

        Click("Passives");
        Assert.False(Category(pane, PartCategories.Passives).IsExpanded);
        Click("Passives"); // At once, so it arrives as a double click.
        Assert.True(Category(pane, PartCategories.Passives).IsExpanded);
        Assert.Null(window.Editor.Tool);

        foreach (var name in new[] { PartCategories.Passives, PartCategories.Sources, PartCategories.Ground, PartCategories.Semiconductors, PartCategories.FunctionBlocks, PartCategories.Logic })
        {
            pane.SetExpanded(Category(pane, name), false);
        }

        window.Settle();
        Click("OpAmps");
        Assert.True(Category(pane, "OpAmps").IsExpanded);
        Assert.True(list.GetVisualDescendants().OfType<ListBoxItem>().Count() < 100, "Only the rows in view are built.");
        Save("library-opamps");

        list.ContainerFromItem(Category(pane, "OpAmps"))!.Focus();
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Assert.False(Category(pane, "OpAmps").IsExpanded);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.True(Category(pane, "OpAmps").IsExpanded);

        pane.Query = "ltc345";
        window.Settle();
        Save("library-search");
        window.Close();

        void Click(string title)
        {
            window.Settle();
            var text = list.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == title);
            var at = text.TranslatePoint(new Point(4, 4), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            window.Settle();
        }

        void Save(string name)
        {
            using var frame = window.CaptureRenderedFrame()!;
            Screenshots.Save(frame, name);
        }
    });
}
