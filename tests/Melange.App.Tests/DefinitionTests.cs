using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

/// <summary>The parameters of a sheet in the Inspector and the models of the project in the Library pane.</summary>
public sealed class DefinitionTests
{
    private static SchematicEditorViewModel Editor() => new(LibraryCatalog.CreateBasic());

    [Fact]
    public void The_inspector_edits_the_parameters_of_the_sheet()
    {
        var editor = Editor();
        var inspector = new InspectorViewModel(editor);
        Assert.True(inspector.HasSheet);

        inspector.AddSheetParameterCommand.Execute(null);
        inspector.AddSheetParameterCommand.Execute(null);
        var row = Assert.Single(inspector.SheetParameters);
        row.Name = "R";
        row.Commit();
        Assert.Empty(editor.Sheet!.Parameters); // no value yet
        row.Value = "1M";
        Assert.StartsWith("= 1", row.Interpreted, StringComparison.Ordinal);
        row.Commit();
        Assert.Equal([new("R", "1M")], editor.Sheet!.Parameters);
        Assert.Same(row, Assert.Single(inspector.SheetParameters));

        row.Value = "(1";
        row.Commit();
        Assert.True(row.HasError);
        Assert.Equal("1M", editor.Sheet!.Parameters[0].Value);
        row.Value = "R2*2";
        row.Comment = "load";
        row.Commit();
        Assert.Equal([new("R", "R2*2") { Comment = "load" }], editor.Sheet!.Parameters);

        editor.Undo();
        Assert.Equal("1M", row.Value);
        row.DeleteCommand.Execute(null);
        Assert.Empty(inspector.SheetParameters);
        editor.Undo();
        Assert.Equal("R", Assert.Single(inspector.SheetParameters).Name);
    }

    [Fact]
    public void Models_are_added_changed_and_offered_to_parts()
    {
        var editor = Editor();
        var models = new ProjectModelsViewModel(editor);
        var inspector = new InspectorViewModel(editor);
        var diode = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:diode"), "D1", GridPoint.Origin);
        editor.Apply(new AddObjects(editor.Sheet!.Id, [diode]));
        editor.Selection = new HashSet<ObjectId> { diode.Id };

        models.AddCommand.Execute(null);
        models.Text = ".param a=1";
        models.ApplyCommand.Execute(null);
        Assert.True(models is { IsOpen: true, HasProblem: true });
        models.Text = ".model DX D(IS=1f)\n.model QN NPN(BF=100)";
        Assert.False(models.HasProblem);
        models.ApplyCommand.Execute(null);
        Assert.False(models.IsOpen);
        Assert.Equal([("DX", "D"), ("QN", "NPN")], models.Items.Select(i => (i.Name, i.Kind)));
        var choices = inspector.Parameters.Single(p => p.IsModel).ModelChoices;
        Assert.Equal("DX", choices[0]);
        Assert.DoesNotContain("QN", choices);

        models.AddCommand.Execute(null);
        models.Text = ".model dx D";
        models.ApplyCommand.Execute(null);
        Assert.Contains("already", models.Problem, StringComparison.Ordinal);
        models.CancelCommand.Execute(null);

        models.Items[0].EditCommand.Execute(null);
        Assert.False(models.IsChanged);
        models.Text = ".model DX D(IS=2f)";
        models.ApplyCommand.Execute(null);
        Assert.Equal(".model DX D(IS=2f)", editor.Models[0].Text);
        // Other lines that someone wrote in the models file stay with the model.
        editor.Apply(new SetModel(editor.Models[0], new("DX", ".func f(x) {x}\n.model DX D(IS=2f)")));
        models.Items[0].EditCommand.Execute(null);
        models.Text = ".func f(x) {x}\n.model DX D(IS=3f)";
        models.ApplyCommand.Execute(null);
        Assert.Equal(".func f(x) {x}\n.model DX D(IS=3f)", editor.Models[0].Text);
        editor.Undo();
        editor.Undo();
        models.Items[1].DeleteCommand.Execute(null);
        Assert.Single(models.Items);
        editor.Undo();
        editor.Undo();
        Assert.Equal(".model DX D(IS=1f)", editor.Models[0].Text);
    }

    [Fact]
    public void A_placed_definition_goes_where_it_belongs_in_one_step()
    {
        var editor = Editor();
        DefinitionMove? told = null;
        editor.DefinitionsMoved += (_, moved) => told = moved;

        editor.Apply(new AddObjects(editor.Sheet!.Id, [new Directive(ObjectId.NewId(), GridPoint.Origin, ".param R=1k")]));

        Assert.Empty(editor.Sheet!.Objects);
        Assert.Equal([new("R", "1k")], editor.Sheet.Parameters);
        Assert.Equal(["R"], told!.Parameters);
        editor.Undo();
        Assert.Empty(editor.Sheet!.Parameters);
        Assert.False(editor.CanUndo);

        told = null;
        editor.Apply(new AddObjects(editor.Sheet!.Id, [new Directive(ObjectId.NewId(), GridPoint.Origin, ".tran 1m")]));
        Assert.Single(editor.Sheet!.Objects);
        Assert.Null(told);
    }

    [Fact]
    public Task They_are_edited_in_the_window() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1300, Height = 800 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.Show();
        window.Workbench!.Show(WorkbenchIds.Library);
        window.Workbench.Show(WorkbenchIds.Inspector);
        window.Settle();
        var inspector = window.GetVisualDescendants().OfType<InspectorPane>().Single();
        var add = inspector.FindControl<Button>("AddParameterButton")!;
        add.Focus();
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.Settle();
        window.TypeKeys("rload");
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        window.TypeKeys("4k7");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal([new("rload", "4k7")], window.Editor.Sheet!.Parameters);

        window.LibraryPane.Models.AddCommand.Execute(null);
        window.Settle();
        var text = window.GetVisualDescendants().OfType<ModelEditor>().Single().FindControl<TextBox>("ModelText")!;
        Assert.True(text.IsFocused);
        text.Text = ".model DX D(IS=1f)";
        window.Settle();
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "model-editor");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        window.Settle();
        Assert.Equal("DX", Assert.Single(window.Editor.Models).Name);
        window.Editor.Apply(new SetSheetParameter(window.Editor.Sheet!.Id, null, new("Rmax", "{rload*2}") { Comment = "Twice the load" }));
        window.Settle();
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "definitions");
        window.Close();
    });
}
