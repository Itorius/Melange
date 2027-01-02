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
using Melange.Simulation;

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
        editor.Compile = (_, _) => Task.FromResult(new CompilerBuild(null, [new CompilerError("VaResistor.va", 7, "unexpected token")]));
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
            return Task.FromResult(new CompilerBuild("x", []));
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

    private const string Gate = "#include \"melange.h\"\n\n// An AND gate\nstruct Gate : melange::Block\n{\n    Input a, b;\n    Output q;\n    void changed() override { q = a && b; }\n};\n";

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task A_new_code_block_is_a_file_of_the_project(string theme) => Headless.RunAsync(async () =>
    {
        var window = await Window(theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        var (editor, trusted) = (window.PartEditor, 0);
        editor.TrustCode = () => trusted++;
        editor.SaveProject = () => Task.FromResult(window.SaveProjectAs(Path.Combine(_folder, "project", "test.mproj")));
        editor.New();
        window.Named<ComboBox>("KindBox").SelectedIndex = 3;
        window.Settle();
        Assert.Equal("Counter", editor.Name);
        Assert.Empty(editor.Problems);
        Assert.Equal(["clk", "reset", "count[3:0]", "full"], editor.Pins.Select(p => p.Node));
        Assert.Equal(("limit", "10"), (Assert.Single(editor.Parameters).Name, editor.Parameters[0].Default));
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "part-editor-code-" + theme);
        }

        editor.Compile = (_, _) => throw new InvalidOperationException();
        editor.AgreeToCode = _ => throw new InvalidOperationException();
        editor.CompileCode = (_, _) => Task.FromResult(new CompilerBuild(null, [new CompilerError("Counter.cpp", 15, "expected ;")]));
        await editor.CheckCommand.ExecuteAsync(null);
        Assert.Equal("Line 15: expected ;", Assert.Single(editor.Problems).Text);

        await editor.SaveCommand.ExecuteAsync(null);
        window.Settle();
        Assert.False(editor.IsOpen);
        Assert.Equal(1, trusted);
        Assert.True(File.Exists(Path.Combine(_folder, "project", "library", "code", "Counter.cpp")));
        Assert.Equal("code:Counter.cpp", window.LibraryPane.Selected!.Part.Reference);
        Assert.False(window.LibraryPane.Selected.CanRemove);
        Assert.False(window.Editor.IsDirty);
        Assert.True(window.LibraryPane.PlaceSelected());
        window.Close();
    });

    [Fact]
    public Task A_new_block_can_be_in_Verilog() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        window.SaveProjectAs(Path.Combine(_folder, "project", "test.mproj"));
        var editor = window.PartEditor;
        editor.New();
        window.Named<ComboBox>("KindBox").SelectedIndex = 4;
        window.Settle();
        Assert.Equal("Counter", editor.Name);
        Assert.Empty(editor.Problems);
        Assert.Equal(["clk", "reset", "count[WIDTH-1:0]", "full"], editor.Pins.Select(p => p.Node));
        Assert.Equal(["WIDTH=4", "LIMIT=10"], editor.Parameters.Select(p => $"{p.Name}={p.Default}"));
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "part-editor-verilog");
        }

        var text = editor.Text;
        editor.Text = "// nothing";
        Assert.Contains("needs a module", Assert.Single(editor.Problems).Text, StringComparison.Ordinal);
        editor.Text = text.Replace("module Counter", "module Ticks", StringComparison.Ordinal);
        Assert.Equal("Ticks", editor.Name);

        await editor.SaveCommand.ExecuteAsync(null);
        window.Settle();
        Assert.Equal(["Ticks.v"], Directory.GetFiles(Path.Combine(_folder, "project", "library", "code")).Select(f => Path.GetFileName(f)!)); // No header for C++.

        // On the sheet, its bus is as wide as the part says.
        Assert.Equal("code:Ticks.v", window.LibraryPane.Selected!.Part.Reference);
        var parts = new[] { ("A1", "4"), ("A2", "6") }.Index().Select(p => new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("code:Ticks.v"), p.Item.Item1, new GridPoint(0, p.Index * 160)) { Properties = PropertyBag.Create(("WIDTH", p.Item.Item2)) }).ToList();
        window.Editor.Apply(new AddObjects(window.Editor.Sheet!.Id, [.. parts]));
        window.Editor.Selection = new HashSet<ObjectId> { parts[1].Id };
        window.Settle();
        Assert.Equal([4, 6], parts.Select(p => window.Editor.Catalog.Find(p.Definition.ToString())!.For(p.Properties)!.Pins.Count(pin => pin.Bus is not null)));
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "verilog-on-sheet");
        }

        window.Close();
    });

    [Fact]
    public Task A_code_block_follows_its_file_and_keeps_what_is_being_written() => Headless.RunAsync(async () =>
    {
        var window = await Window();
        window.SaveProjectAs(Path.Combine(_folder, "project", "test.mproj"));
        window.Editor.Session.WriteCode(new CodeFile("gate.cpp", Gate));
        var placed = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("code:gate.cpp"), "A1", GridPoint.Origin);
        window.Editor.Apply(new AddObjects(window.Editor.Sheet!.Id, [placed, new NetLabel(ObjectId.NewId(), GridPoint.Origin, "in")]));
        window.Editor.Selection = new HashSet<ObjectId> { placed.Id };
        window.Settle();
        window.Inspector.OpenPartCommand.Execute(null);
        window.Settle();
        var editor = window.PartEditor;
        Assert.Equal((true, "An AND gate"), (editor.IsOpen, editor.Description));
        Assert.True(window.Named<Button>("OpenOutside").IsVisible);

        // Another program saves it.
        var path = Path.Combine(_folder, "project", "library", "code", "gate.cpp");
        File.WriteAllText(path, Gate.Replace("a, b", "x, a, b", StringComparison.Ordinal));
        window.Editor.Session.RereadCode();
        window.Settle();
        Assert.Equal(["x", "a", "b", "q"], editor.Pins.Select(p => p.Node));
        Assert.Contains(((MainWindowViewModel)window.DataContext!).Notifications.History, n => n.Title == "A1 has other pins now" && n.Message!.Contains("a of A1", StringComparison.Ordinal));

        editor.Text += "// here";
        File.WriteAllText(path, Gate);
        window.Editor.Session.RereadCode();
        Assert.EndsWith("// here", editor.Text, StringComparison.Ordinal);
        Assert.Contains(editor.Problems, p => p.Text.Contains("Another program", StringComparison.Ordinal));

        // The code may be someone else's, so compiling it is asked about.
        editor.AgreeToCode = files => Task.FromResult(files is not ["gate.cpp"]);
        editor.CompileCode = (_, _) => throw new InvalidOperationException();
        await editor.CheckCommand.ExecuteAsync(null);

        await editor.SaveCommand.ExecuteAsync(null);
        Assert.EndsWith("// here", File.ReadAllText(path), StringComparison.Ordinal);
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
