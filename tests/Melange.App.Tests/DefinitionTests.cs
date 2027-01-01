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
    public Task The_inspector_edits_the_parameters_of_the_sheet() => Headless.RunAsync(() =>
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
    });

    [Fact]
    public async Task Models_are_added_changed_and_offered_to_parts()
    {
        var editor = Editor();
        var library = new LibraryPaneViewModel(editor);
        var models = library.Models;
        LibraryPartItem[] Items() => [.. library.Parts.Where(p => p.Model is not null)];
        var inspector = new InspectorViewModel(editor);
        var diode = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:diode"), "D1", GridPoint.Origin);
        editor.Apply(new AddObjects(editor.Sheet!.Id, [diode]));
        editor.Selection = new HashSet<ObjectId> { diode.Id };

        models.New();
        models.Text = ".param a=1";
        models.ApplyCommand.Execute(null);
        Assert.True(models is { IsOpen: true, HasProblem: true });
        models.Text = ".model DX D(IS=1f)\n.model QN NPN(BF=100)";
        Assert.False(models.HasProblem);
        models.ApplyCommand.Execute(null);
        Assert.False(models.IsOpen);
        Assert.Equal([("DX", "D model"), ("QN", "NPN model")], Items().Select(i => (i.Name, i.Description)));
        var choices = inspector.Parameters.Single(p => p.IsModel).ModelChoices;
        Assert.Equal("DX", choices[0]);
        Assert.DoesNotContain("QN", choices);

        models.New();
        models.Text = ".model dx D";
        models.ApplyCommand.Execute(null);
        Assert.Contains("already", models.Problem, StringComparison.Ordinal);
        models.CancelCommand.Execute(null);

        library.Edit(Items()[0]);
        Assert.False(models.IsChanged);
        models.Text = ".model DX D(IS=2f)";
        models.ApplyCommand.Execute(null);
        Assert.Equal(".model DX D(IS=2f)", editor.Models[0].Text);
        // Other lines that someone wrote in the models file stay with the model.
        editor.Apply(new SetModel(editor.Models[0], new("DX", ".func f(x) {x}\n.model DX D(IS=2f)")));
        library.Edit(Items()[0]);
        models.Text = ".func f(x) {x}\n.model DX D(IS=3f)";
        models.ApplyCommand.Execute(null);
        Assert.Equal(".func f(x) {x}\n.model DX D(IS=3f)", editor.Models[0].Text);
        editor.Undo();
        editor.Undo();
        await library.RemoveAsync(Items()[1]);
        Assert.Single(Items());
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

    [Theory]
    [InlineData("Rl|", "{Rload}", "{Rload}")]
    [InlineData("{2*rl|}", "Rload", "{2*Rload}")]
    [InlineData("PULSE(0 lo| 1m)", "{Rload}", "PULSE(0 {Rload} 1m)")]
    [InlineData("{sq|", "sqrt(", "{sqrt(")]
    [InlineData("{a} vh|", "{Vhigh}", "{a} {Vhigh}")]
    [InlineData("4k|", null, "")]
    [InlineData("4k7r|", null, "")]
    [InlineData("1.r|", null, "")]
    [InlineData("{Rload|}", null, "")]
    [InlineData("SINE|(0 1 1k)", null, "")]
    [InlineData("|", null, "")]
    public void Values_suggest_parameters(string typed, string? item, string expected)
    {
        var caret = typed.IndexOf('|', StringComparison.Ordinal);
        var text = typed.Remove(caret, 1);
        var completion = Completion.OfParameters(text, caret, ["Rload", "Vhigh"]);
        Assert.Equal(item is null ? [] : [item], completion.Items);
        if (item is not null)
        {
            Assert.Equal(expected, completion.Apply(text, item).Text);
        }
    }

    [Fact]
    public void All_parameters_are_listed_on_request() =>
        Assert.Equal(["{Rload}", "{Vhigh}"], Completion.OfParameters("", 0, ["Rload", "Vhigh"], all: true).Items);

    [Fact]
    public Task Values_use_parameters_in_the_inspector_and_the_waveform_editor() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1300, Height = 800 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.Show();
        window.Workbench!.Show(WorkbenchIds.Inspector);
        var editor = window.Editor;
        var sheet = editor.Sheet!.Id;
        editor.Apply(new SetSheetParameter(sheet, null, new("rload", "4k7")));
        editor.Apply(new SetSheetParameter(sheet, null, new("vhigh", "{rload/1k}")));
        ComponentInstance Part(string kind, string name, string value, int x) =>
            new(ObjectId.NewId(), ComponentRef.Parse($"melange-basic:{kind}"), name, new GridPoint(x, 0)) { Properties = PropertyBag.Create(("value", value)) };
        var (r, v) = (Part("resistor", "R1", "1k", 0), Part("voltage", "V1", "PULSE(0 {vhigh} 0 1u 1u 0.5m 1m)", 200));
        editor.Apply(new AddObjects(sheet, [r, v]));
        editor.Selection = new HashSet<ObjectId> { r.Id };
        window.Settle();

        // Enter takes the suggestion, and the next one applies the value.
        var pane = window.GetVisualDescendants().OfType<InspectorPane>().Single();
        pane.FocusFirstField();
        window.TypeKeys("rl");
        window.Settle();
        var box = (TextBox)window.FocusManager!.GetFocusedElement()!;
        Assert.Equal(["{rload}"], CompletionBehavior.ItemsOf(box));
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "parameter-completion");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal("{rload}", box.Text);
        Assert.Equal("1k", editor.Sheet!.Get<ComponentInstance>(r.Id).Properties["value"]);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal("{rload}", editor.Sheet!.Get<ComponentInstance>(r.Id).Properties["value"]);
        Assert.StartsWith("= 4.7", window.Inspector.Parameters.Single(p => p.Name == "value").Interpreted, StringComparison.Ordinal);

        editor.Selection = new HashSet<ObjectId> { v.Id };
        window.Settle();
        window.Inspector.Parameters.Single(p => p.IsWaveform).EditWaveformCommand.Execute(null);
        window.Settle();
        var waveform = window.Inspector.Waveform;
        Assert.Null(waveform.Message);
        Assert.Equal(4.7, waveform.Traces.Single().YExtent(new(0, 1)).Max, 9);
        Assert.Equal("= 4.7 V", waveform.Fields[1].Interpreted);
        Assert.Equal(["{vhigh}"], waveform.Fields[1].Complete!("vh", 2, false).Items);
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "waveform-parameter");
        waveform.Fields[1].Text = "{vhigh/3}";
        Assert.Equal("= 1.57 V", waveform.Fields[1].Interpreted);
        waveform.Fields[1].Text = "{unknown}";
        Assert.NotNull(waveform.Message);
        Assert.True(waveform.CanApply);
        window.Close();
    });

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

        window.LibraryPane.Models.New();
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
