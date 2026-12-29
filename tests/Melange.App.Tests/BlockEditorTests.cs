using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Controls.Schematic;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;

namespace Melange.App.Tests;

/// <summary>Several sheets, and sheets as blocks, in the editor.</summary>
public sealed class BlockEditorTests
{
    private static void Click(MainWindow window, SchematicCanvas canvas, GridPoint at, int times = 1)
    {
        var point = canvas.TranslatePoint(canvas.View.ToScreen(at), window)!.Value;
        window.MouseMove(point);
        for (var i = 0; i < times; i++)
        {
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }

        window.Settle();
    }

    private static void Press(MainWindow window, Control button)
    {
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.Settle();
    }

    [Fact]
    public Task Make_a_sheet_with_ports_place_it_twice_open_it_and_go_back() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        var editor = window.Editor;
        var canvas = window.Named<SchematicCanvas>("Canvas");
        var main = editor.Sheet!;

        // A new sheet with an RC filter between two ports.
        Assert.True(window.Commands.Execute(Commands.AppCommands.AddSheet));
        Assert.Equal("Sheet 2", editor.Sheet!.Name);
        editor.RenameSheet(editor.Sheet.Id, "Filter");
        var filter = editor.Sheet!.Id;
        var names = new Queue<string>(["in", "out"]);
        canvas.TextPrompt = _ => Task.FromResult<string?>(names.Dequeue());
        canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.H, RawInputModifiers.None);
        Click(window, canvas, new GridPoint(64, 64));
        window.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.None);
        Click(window, canvas, new GridPoint(256, 64));
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Equal([("in", PortDirection.Input), ("out", PortDirection.Output)], editor.Sheet!.Ports.Select(p => (p.Name, p.Direction)));
        editor.Apply(new AddObjects(filter,
        [
            new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), "R1", new GridPoint(128, 64), Orientation.R0, PropertyBag.Create([("value", "{R}")])),
            new Directive(ObjectId.NewId(), new GridPoint(64, 192), ".param R=1k"),
        ]));
        Save(window, "block-sheet");

        // Placed twice on the first sheet.
        editor.ShowSheet(main.Id);
        window.Settle();
        editor.StartPlacing(filter);
        window.Settle();
        Click(window, canvas, new GridPoint(64, 64));
        Click(window, canvas, new GridPoint(320, 64));
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.Settle();
        var blocks = editor.Sheet!.Components.OrderBy(c => c.Designator).ToList();
        Assert.Equal(["X1", "X2"], blocks.Select(c => c.Designator));
        Assert.All(blocks, b => Assert.Equal(["in", "out"], editor.Catalog.FindSymbol(b.Definition.ToString())!.Pins.Select(p => p.Name)));

        // Selected, a block shows its sheet's parameters.
        editor.Selection = new HashSet<ObjectId> { blocks[1].Id };
        window.Settle();
        Assert.Equal("Filter", window.Inspector.Title);
        Assert.Equal("Default: 1k", Assert.Single(window.Inspector.Parameters).Interpreted);
        Save(window, "block-placed");

        // The Project pane has the sheet under both blocks.
        var sheet = Assert.Single(window.Project.Groups[0].Children);
        Assert.Equal(["X1: Filter", "X2: Filter"], sheet.Children.Select(c => c.Title));
        window.Project.Open(sheet.Children[0]);
        Assert.Equal(BlockPath.Root.Enter(blocks[0].Id), editor.Path);
        Assert.True(sheet.Children[0].IsCurrent);
        Assert.False(sheet.Children[1].IsCurrent);
        window.Project.Open(sheet);
        window.Settle();

        // Double click opens it, seen through X2; up goes back.
        canvas.ZoomToFit();
        Click(window, canvas, new GridPoint(400, 64), times: 2);
        Assert.Equal(filter, editor.Sheet!.Id);
        Assert.Equal(BlockPath.Root.Enter(blocks[1].Id), editor.Path);
        Assert.Equal("Main / X2", window.Named<TextBlock>("PathTextBlock").Text);
        Save(window, "block-opened");

        window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        window.Settle();
        Assert.Equal(main.Id, editor.Sheet!.Id);
        Assert.Equal([blocks[1].Id], editor.Selection);
        Assert.False(editor.CanGoUp);
        window.Close();
    });

    private static void Save(MainWindow window, string name)
    {
        window.Settle();
        using var frame = window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, name);
    }

    /// <summary>An editor with an empty Main sheet and a sheet with the ports a and b, placed as X1.</summary>
    private static (SchematicEditorViewModel Editor, Port A, ComponentInstance Block) WithBlock()
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        var main = editor.Sheet!.Id;
        editor.AddSheet();
        var a = new Port(ObjectId.NewId(), new GridPoint(0, 0), "a", PortDirection.Input);
        editor.Apply(new AddObjects(editor.Sheet!.Id, [a, new Port(ObjectId.NewId(), new GridPoint(0, 64), "b", PortDirection.Input)]));
        var block = new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(editor.Sheet!.Id), "X1", new GridPoint(0, 0));
        editor.Apply(new AddObjects(main, [block]));
        Assert.Null(editor.Error);
        return (editor, a, block);
    }

    [Fact]
    public Task Changing_a_port_updates_the_blocks_pins() => Headless.RunAsync(() =>
    {
        var (editor, a, block) = WithBlock();
        string[] Pins() => [.. editor.Catalog.FindSymbol(block.Definition.ToString())!.Pins.Select(p => p.Name)];
        var inspector = new InspectorViewModel(editor);

        editor.Selection = new HashSet<ObjectId> { a.Id };
        Assert.True(inspector.HasPort);
        inspector.PortName = "clk";
        inspector.CommitPortName();
        inspector.PortDirectionIndex = 1;

        editor.GoUp();
        Assert.Equal(["clk", "b"], Pins());
        Assert.Equal(new GridPoint(160, 0), editor.Catalog.FindSymbol(block.Definition.ToString())!.FindPin("clk")!.Position);

        // Undone on another sheet, so that sheet is shown.
        editor.Undo();
        Assert.Equal(BlockPath.Root.Enter(block.Id), editor.Path);
        editor.Undo();
        editor.GoUp();
        Assert.Equal(["a", "b"], Pins());
    });

    [Fact]
    public Task The_shown_sheet_follows_what_happens_to_it() => Headless.RunAsync(() =>
    {
        var (editor, a, block) = WithBlock();
        var child = editor.Sheet!;
        Assert.Equal("Main / X1", editor.PathText); // it became a block while it was shown

        // The block goes: the sheet is at the top level again.
        editor.Apply(new RemoveObjects(editor.Session.Schematic.Sheets[0].Id, [block.Id]));
        Assert.Equal(child.Id, editor.Sheet!.Id);
        Assert.True(editor.Path.IsRoot);

        // The sheet goes: another one is shown, and undo brings it back.
        editor.RemoveSheet(child.Id);
        Assert.Equal("Main", editor.Sheet!.Name);
        Assert.Equal(["Main"], editor.Sheets.Select(s => s.Name));
        editor.Undo();
        Assert.Equal(["Main", "Sheet 2"], editor.Sheets.Select(s => s.Name));

        // A problem on another sheet leads there.
        editor.Reveal([a.Id]);
        Assert.Equal(child.Id, editor.Sheet!.Id);
        Assert.Equal([a.Id], editor.Selection);
        Assert.False(editor.Sheets.Single(s => s.IsCurrent).CanPlace);
    });
}
