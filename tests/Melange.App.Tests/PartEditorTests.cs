using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Models;
using Melange.Application.Settings;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library.VerilogA;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulation.VerilogA;

namespace Melange.App.Tests;

/// <summary>Making and changing parts in the part editor.</summary>
public sealed class PartEditorTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("melange-parts-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task<MainWindow> Window(ThemeVariant? theme = null)
    {
        var window = new MainWindow { Width = 1200, Height = 800, RequestedThemeVariant = theme };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.Show();
        window.UseSettings(new SettingsService(new SettingsStore(Path.Combine(_folder, "settings.json"))));
        window.SettingsPage.Theme = theme == ThemeVariant.Dark ? ThemePreference.Dark : ThemePreference.Light;
        await window.UseModelsAsync();
        window.Settle();
        return window;
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task A_new_spice_part_is_saved_and_ready_to_place(string theme) => Headless.RunAsync(async () =>
    {
        var window = await Window(theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        window.Commands.Execute(AppCommands.NewPart);
        window.Settle();
        var editor = window.PartEditor;
        Assert.True(editor.IsOpen);
        Assert.Equal("LowPass", editor.Name);
        Assert.Empty(editor.Problems);
        window.Named<TextBox>("DescriptionBox").Text = "An RC filter";
        editor.Parameters[0].UnitIndex = 1;
        editor.Parameters[0].Description = "Resistance";
        window.Settle();
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "part-editor-spice-" + theme);
        }

        window.Named<TextBox>("SourceText").Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);
        window.Settle();

        Assert.False(editor.IsOpen);
        Assert.Equal("project:LowPass", Assert.Single(window.Editor.Parts).Reference.ToString());
        Assert.Equal("LowPass", window.LibraryPane.Selected!.Name);
        Assert.Equal("An RC filter", window.LibraryPane.Selected.Description);
        Assert.False(window.LibraryPane.Selected.CanUpdate);
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "part-editor-saved-" + theme);
        }

        Assert.True(window.LibraryPane.PlaceSelected());
        window.Close();
    });

    [Fact]
    public Task A_new_verilog_a_part_can_be_compiled_and_is_trusted() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        var editor = window.PartEditor;
        editor.New();
        window.Named<ComboBox>("KindBox").SelectedIndex = 2;
        window.Settle();
        Assert.Equal("VaResistor", editor.Name);
        Assert.True(window.Named<Button>("CheckPart").IsVisible);
        Assert.Empty(editor.Problems);
        List<VerilogAModel> trusted = [];
        editor.Trust = trusted.Add;
        editor.Compile = (_, _) => Task.FromResult(new VerilogABuild(null, [new VerilogAError("VaResistor.va", 7, "unexpected token")]));
        await editor.CheckCommand.ExecuteAsync(null);
        window.Settle();
        Assert.Equal("Line 7: unexpected token", Assert.Single(editor.Problems).Text);
        editor.Problems[0].ShowCommand.Execute(null);
        Assert.StartsWith("  (* desc=\"Resistance\"", window.Named<TextBox>("SourceText").SelectedText, StringComparison.Ordinal);
        window.Settle();
        using var frame = window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "part-editor-verilog-a");

        editor.SaveCommand.Execute(null);

        Assert.Equal("VaResistor", Assert.Single(trusted).Module);
        Assert.Equal("project:VaResistor", Assert.Single(window.Editor.Parts).Reference.ToString());
        window.Close();
    });

    [Fact]
    public Task A_model_that_came_with_the_project_is_compiled_only_after_a_yes() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        var editor = window.PartEditor;
        editor.New();
        editor.KindIndex = 2;
        List<VerilogAModel> trusted = [];
        editor.IsTrusted = _ => false;
        editor.Trust = trusted.Add;
        editor.SaveCommand.Execute(null);
        trusted.Clear();
        var (asked, compiled) = (0, 0);
        editor.Agree = _ => Task.FromResult(++asked > 1);
        editor.Compile = (_, _) =>
        {
            compiled++;
            return Task.FromResult(new VerilogABuild("x", []));
        };

        Assert.Null(editor.Edit(ComponentRef.Parse("project:VaResistor")));
        editor.Text += "\n// changed";
        await editor.CheckCommand.ExecuteAsync(null);
        Assert.Equal((1, 0), (asked, compiled));
        editor.SaveCommand.Execute(null);
        Assert.Empty(trusted);

        Assert.Null(editor.Edit(ComponentRef.Parse("project:VaResistor")));
        await editor.CheckCommand.ExecuteAsync(null);
        Assert.Equal((2, 1), (asked, compiled));
        Assert.Equal("It compiles without errors.", editor.CheckText);
        window.Close();
    });

    [Fact]
    public Task A_placed_part_is_edited_from_the_inspector_with_one_undo_step() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        var editor = window.PartEditor;
        editor.New();
        editor.SaveCommand.Execute(null);
        var sheet = window.Editor.Sheet!.Id;
        var placed = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("project:LowPass"), "X1", GridPoint.Origin);
        window.Editor.Apply(new AddObjects(sheet, [placed]));
        window.Editor.Selection = new HashSet<ObjectId> { placed.Id };
        window.Settle();
        Assert.True(window.Inspector.CanEditPart);

        window.Inspector.OpenPartCommand.Execute(null);
        window.Settle();
        Assert.True(editor.IsOpen);
        Assert.False(editor.IsNew);
        editor.Name = "Filter";
        editor.Text = editor.Text.Replace("C=100n", "C=100n L=1u", StringComparison.Ordinal);
        editor.Pins[2].SideIndex = (int)PinSide.Bottom;
        window.Settle();
        Assert.Contains(editor.Problems, p => p.Text.Contains("on the sheets", StringComparison.Ordinal));
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "part-editor-edit");
        }

        editor.SaveCommand.Execute(null);
        window.Settle();

        Assert.Equal("project:Filter", window.Editor.Sheet!.Components.Single().Definition.ToString());
        Assert.Contains(window.Inspector.Parameters, p => p.Name == "L");
        window.Editor.Undo();
        Assert.Equal("project:LowPass", window.Editor.Sheet!.Components.Single().Definition.ToString());
        Assert.Equal("project:LowPass", Assert.Single(window.Editor.Parts).Reference.ToString());
        window.Close();
    });

    [Fact]
    public Task Mistakes_keep_the_preview_and_prevent_saving() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        var editor = window.PartEditor;
        editor.New();
        var preview = editor.Preview;
        editor.Text = ".subckt LowPass IN OUT GND\nR1 IN OUT 1k";

        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.True(Assert.Single(editor.Problems).IsError);
        Assert.Same(preview, editor.Preview);
        Assert.Equal(3, editor.Pins.Count);
        window.Settle();
        using var frame = window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "part-editor-mistake");

        editor.Text += "\n.ends";
        Assert.True(editor.SaveCommand.CanExecute(null));
        editor.Name = "";
        Assert.False(editor.SaveCommand.CanExecute(null));
        window.Close();
    });

    [Fact]
    public Task Shapes_and_pin_places_are_chosen() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        var editor = window.PartEditor;
        editor.New();
        window.Settle();
        window.Named<ComboBox>("ShapeBox").SelectedItem = editor.Shapes.Single(s => s.Shape == PartShape.Nmos);
        window.Settle();
        Assert.Equal(["Drain", "Gate", "Source"], editor.Pins.Select(p => p.Place));
        var nodes = editor.Pins.Select(p => p.Node).ToArray();
        editor.Pins[0].MoveDownCommand.Execute(null);
        Assert.Equal([nodes[1], nodes[0], nodes[2]], editor.Pins.Select(p => p.Node));
        window.Settle();
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "part-editor-shape");
        }

        editor.Shape = editor.Shapes.Single(s => s.Shape == PartShape.Box);
        Assert.All(editor.Pins, p => Assert.True(p.HasSide));
        editor.Shape = editor.Shapes[0];
        Assert.Equal("Automatic", editor.Shape!.Title);
        window.Close();
    });

    [Fact]
    public Task Escape_asks_before_changes_are_lost() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        var editor = window.PartEditor;
        var asked = 0;
        editor.ConfirmDiscard = () => Task.FromResult(++asked > 1);
        editor.New();
        window.Settle();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(editor.IsOpen);
        Assert.Equal(0, asked);

        editor.New();
        window.Settle();
        window.TypeKeys("x");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.True(editor.IsOpen);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(editor.IsOpen);
        Assert.Empty(window.Editor.Parts);
        window.Close();
    });

    [Fact]
    public Task A_part_and_a_model_are_deleted_only_after_a_yes() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        window.PartEditor.New();
        window.PartEditor.SaveCommand.Execute(null);
        var sheet = window.Editor.Sheet!.Id;
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("project:LowPass"), "X1", GridPoint.Origin);
        var diode = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:diode"), "D1", new(400, 0));
        window.Editor.Apply(new AddObjects(sheet, [part, diode]));
        window.Editor.Selection = new HashSet<ObjectId> { diode.Id };
        window.Settle();

        // The pencil at the model of a part writes one for it.
        var model = window.Inspector.Parameters.Single(p => p.IsModel);
        Assert.True(model.CanEditModel);
        model.EditModelCommand!.Execute(null);
        var models = window.LibraryPane.Models;
        Assert.Equal(".model MyD D()", models.Text);
        Assert.False(models.IsChanged);
        models.ApplyCommand.Execute(null);
        Assert.Equal("MyD", ((ComponentInstance)window.Editor.Sheet!.Objects[diode.Id]).Properties["model"]);
        window.Inspector.Parameters.Single(p => p.IsModel).EditModelCommand!.Execute(null);
        Assert.Equal("Model MyD", models.Title);
        models.CancelCommand.Execute(null);

        // It is listed with the parts, but is not one.
        var pane = window.LibraryPane;
        Assert.Equal(["LowPass", "MyD"], pane.Rows.OfType<LibraryCategoryItem>().First().Parts.Select(p => p.Name));
        pane.SelectedRow = pane.Parts[1];
        Assert.False(pane.PlaceSelected());
        window.Workbench!.Show(Workbench.WorkbenchIds.Inspector);
        window.Settle();
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "library-project-parts");
        }

        await Delete(pane.Parts[1], "Cancel");
        Assert.Single(window.Editor.Models);
        await Delete(pane.Parts[1], "Delete");
        Assert.Empty(window.Editor.Models);
        await Delete(pane.Parts[0], "Cancel");
        Assert.Single(window.Editor.Parts);
        await Delete(pane.Parts[0], "Delete");
        Assert.Empty(window.Editor.Parts);
        window.Editor.Undo();
        Assert.Single(window.Editor.Parts);
        window.Close();

        async Task Delete(LibraryPartItem item, string answer)
        {
            var deleting = pane.RemoveAsync(item);
            var dialog = Assert.Single(window.OwnedWindows.OfType<ChoiceDialog>());
            dialog.Settle();
            if (item.Model is null)
            {
                using var frame = dialog.CaptureRenderedFrame()!;
                Screenshots.Save(frame, "delete-part");
            }

            dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, answer)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await deleting;
        }
    });
}
