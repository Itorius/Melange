using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Melange.App.Commands;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core.Geometry;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

public sealed class SchematicEditorTests
{
    [Fact]
    public void The_library_pane_searches_and_previews()
    {
        var pane = new LibraryPaneViewModel(new SchematicEditorViewModel(LibraryCatalog.CreateBasic()));

        pane.Query = "capac";

        var item = Assert.Single(pane.Parts);
        Assert.Equal("capacitor", item.Name);
        Assert.Same(item, pane.Selected);
        Assert.Equal("capacitor", Assert.Single(pane.Preview!.Components).Definition.Name);
        Assert.False(string.IsNullOrEmpty(item.SourceName));

        pane.Query = "zzzz";
        Assert.True(pane.IsEmpty);
        Assert.Null(pane.Preview);
    }

    [Fact]
    public void Edits_go_through_the_session_and_undo()
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        var sheet = editor.Sheet!;
        var wire = new Wire(Melange.Core.ObjectId.NewId(), new GridPoint(0, 0), new GridPoint(64, 0));

        editor.Apply(new AddObjects(sheet.Id, [wire]));
        Assert.Single(editor.Sheet!.Wires);
        Assert.True(editor.CanUndo);

        editor.Undo();
        Assert.Empty(editor.Sheet!.Wires);
        Assert.True(editor.CanRedo);

        // A rejected edit leaves the document alone and says why.
        editor.Apply(new RemoveObjects(sheet.Id, [wire.Id]));
        Assert.NotNull(editor.Error);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public Task Search_then_place_from_the_pane() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.Library);
        var editor = window.Editor;

        var search = window.Named<TextBox>("SearchBox");
        search.Focus();
        window.KeyTextInput("resist");
        window.Settle();
        Assert.Equal("resistor", Assert.Single(window.LibraryPane.Parts).Name);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.Settle();
        var place = Assert.IsType<PlaceTool>(editor.Tool);
        Assert.Equal("R", place.Prefix);
        Assert.True(window.Workbench.IsVisible(WorkbenchIds.SchematicDocument));

        var canvas = window.Named<SchematicCanvas>("Canvas");
        Assert.Same(place, canvas.ActiveTool);
        var at = canvas.TranslatePoint(canvas.View.ToScreen(new GridPoint(64, 64)), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.Settle();

        var placed = Assert.Single(editor.Sheet!.Components);
        Assert.Equal("R1", placed.Designator);
        Assert.Equal(new GridPoint(64, 64), placed.Position);
        Assert.Equal("Add R1", editor.Session.UndoLabel);
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "schematic-editor");
        }

        // Esc ends placing; Insert brings the same part back; Ctrl+Z takes the resistor away.
        canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(editor.Tool);
        Assert.True(window.Commands.Execute(AppCommands.RepeatPlacement));
        Assert.Equal("R", Assert.IsType<PlaceTool>(editor.Tool).Prefix);
        Assert.True(window.Commands.Execute(AppCommands.Undo));
        Assert.Empty(editor.Sheet!.Components);
        window.Close();
    });
}
