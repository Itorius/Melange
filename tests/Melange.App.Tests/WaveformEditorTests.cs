using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Melange.Application;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Library.Basic;
using Melange.Schematic;

namespace Melange.App.Tests;

/// <summary>The waveform editor: its fields and its text are the same value, and Apply gives it to the part.</summary>
public sealed class WaveformEditorTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static WaveformViewModel Open(string text, Action<string>? apply = null)
    {
        var editor = new WaveformViewModel();
        editor.Open("V1", BasicLibrary.VoltageSource.FindParameter("value")!, text, apply ?? (_ => { }));
        return editor;
    }

    private static WaveformFieldViewModel Field(WaveformViewModel editor, string name) => editor.Fields.Single(f => f.Definition.Name == name);

    [Fact]
    public void Fields_and_text_change_each_other()
    {
        var editor = Open("PULSE(0 5 0 1n 1n 5u 10u)");
        Assert.Equal("Waveform of V1", editor.Title);
        Assert.Equal("Pulse", WaveformViewModel.Kinds[editor.KindIndex]);
        Assert.Equal(["0", "5", "0", "1n", "1n", "5u", "10u", ""], editor.Fields.Select(f => f.Text));
        Assert.Equal("High (V)", editor.Fields[1].Label);
        Assert.False(editor.IsChanged);

        Field(editor, "High").Text = "3.3";
        Assert.Equal("PULSE(0 3.3 0 1n 1n 5u 10u)", editor.Text);
        Assert.Equal(3.3, editor.Traces.Single().YExtent(new(0, 1)).Max, 9);

        var high = Field(editor, "High");
        editor.Text = "PULSE(0 12 0 1n 1n 5u 10u)";
        Assert.Same(high, Field(editor, "High"));
        Assert.Equal("12", high.Text);

        editor.Text = "SINE(0 1 1k)";
        Assert.Equal("Sine", WaveformViewModel.Kinds[editor.KindIndex]);
        Assert.Equal(["0", "1", "1k", "", "", "", ""], editor.Fields.Select(f => f.Text));
    }

    [Fact]
    public void Another_kind_starts_with_the_level_and_the_first_one_is_remembered()
    {
        var editor = Open("5");
        editor.KindIndex = Kind("Pulse");
        Assert.Equal("PULSE(0 5 0 1u 1u 0.5m 1m)", editor.Text);
        Field(editor, "Period").Text = "2m";
        editor.KindIndex = Kind("Points");
        Assert.Equal("PWL(0 0 1m 5 2m 0)", editor.Text);
        editor.KindIndex = Kind("Pulse");
        Assert.Equal("PULSE(0 5 0 1u 1u 0.5m 2m)", editor.Text);
        for (var i = 0; i < WaveformViewModel.Kinds.Count; i++)
        {
            editor.KindIndex = i;
            Assert.Null(editor.Message);
            Assert.True(editor.CanApply);
            Assert.Single(editor.Traces);
        }

        static int Kind(string name) => WaveformViewModel.Kinds.ToList().IndexOf(name);
    }

    [Fact]
    public void Points_are_added_changed_and_removed()
    {
        var editor = Open("PWL(0 0 1m 1)");
        Assert.True(editor.IsPoints);
        editor.AddPointCommand.Execute(null);
        Assert.Equal("Point 3 needs a time and a value.", editor.Message);
        Assert.False(editor.CanApply);
        editor.Points[2].Time.Text = "0.5m";
        editor.Points[2].Value.Text = "3";
        Assert.Equal("Point 3 is earlier than the point before it.", editor.Message);
        editor.Points[2].Time.Text = "+1m";
        Assert.Null(editor.Message);
        Assert.Equal("PWL(0 0 1m 1 +1m 3)", editor.Text);
        editor.RemovePointCommand.Execute(editor.Points[1]);
        Assert.Equal("PWL(0 0 +1m 3)", editor.Text);
    }

    [Fact]
    public void Parameters_and_files_have_no_preview_but_can_be_used()
    {
        var editor = Open("SINE(0 {A} 1k)");
        Assert.Equal("No preview: {A} gets its value when the simulation runs.", editor.Message);
        Assert.Empty(editor.Traces);
        Assert.True(editor.CanApply);
        Field(editor, "Offset").Text = "x";
        Assert.False(editor.CanApply);

        editor = Open("PWL file=\"in.txt\"");
        Assert.Equal((-1, true, 0), (editor.KindIndex, editor.CanApply, editor.Fields.Count));
        Assert.Equal("This waveform is used as it is written, without a preview.", editor.Message);
        editor.Text = "nonsense(";
        Assert.False(editor.CanApply);
    }

    [Fact]
    public void Apply_gives_the_text_once_and_only_when_it_changed()
    {
        List<string> applied = [];
        var editor = Open("PULSE(0,1)", applied.Add);
        editor.ApplyCommand.Execute(null);
        Assert.Empty(applied);
        Assert.False(editor.IsOpen);
        editor.Open("V1", BasicLibrary.VoltageSource.FindParameter("value")!, "1", applied.Add);
        editor.Text = "2";
        editor.CancelCommand.Execute(null);
        Assert.Empty(applied);
        editor.Open("V1", BasicLibrary.VoltageSource.FindParameter("value")!, "1", applied.Add);
        editor.Text = "2";
        editor.ApplyCommand.Execute(null);
        Assert.Equal(["2"], applied);
    }

    [Fact]
    public Task Every_field_takes_typing_and_no_key_reaches_the_window_behind() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.Show();
        Assert.Null(await window.OpenProjectAsync(RcProject.Create(_folder).Session.Path!));
        var sheet = window.Editor.Sheet;
        var editor = window.Inspector.Waveform;
        editor.Open("V1", BasicLibrary.VoltageSource.FindParameter("value")!, "PWL(0 0 1m 1)", _ => { });
        window.Settle();
        Replace(window.Named<ItemsControl>("PointList").GetVisualDescendants().OfType<TextBox>().Last(), "2.5");
        Assert.Equal("PWL(0 0 1m 2.5)", editor.Text);

        editor.Text = "PULSE(0 1)";
        window.Settle();
        Replace(window.Named<ItemsControl>("FieldList").GetVisualDescendants().OfType<TextBox>().ElementAt(1), "3.3");
        Assert.Equal("PULSE(0 3.3)", editor.Text);
        Replace(window.Named<ItemsControl>("FieldList").GetVisualDescendants().OfType<TextBox>().ElementAt(2), "{c}");
        Assert.Equal("PULSE(0 3.3 {c})", editor.Text);
        Replace(window.Named<TextBox>("WaveformText"), "4k7");
        Assert.Equal("4k7", editor.Text);

        // Shortcuts of the window do nothing while the editor is open.
        window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, null);
        window.KeyPress(Key.A, RawInputModifiers.Alt, PhysicalKey.A, null);
        window.Named<ComboBox>("KindBox").Focus();
        window.KeyPress(Key.C, RawInputModifiers.None, PhysicalKey.C, "c");
        window.Settle();
        Assert.False(window.PaletteViewModel.IsOpen);
        Assert.Null(window.Editor.Tool);
        Assert.Same(sheet, window.Editor.Sheet);
        Assert.True(editor.IsOpen);
        window.Close();

        void Replace(TextBox box, string text)
        {
            var at = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Assert.True(box.IsFocused);
            box.SelectAll();
            window.TypeKeys(text);
        }
    });

    [Theory]
    [InlineData(1440, 900, false)]
    [InlineData(640, 700, true)]
    public Task The_Inspector_opens_it_and_Enter_applies_one_undo_step(int width, int height, bool dark) => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = width, Height = height };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        window.Show();
        Assert.Null(await window.OpenProjectAsync(RcProject.Create(_folder).Session.Path!));
        var source = Source();
        window.Editor.Selection = new HashSet<Core.ObjectId> { source.Id };
        window.Settle();
        var row = window.Inspector.Parameters.Single(p => p.Name == "value");
        Assert.True(row.IsWaveform);
        Assert.False(window.Inspector.Parameters.Single(p => p.Name == "ac").IsWaveform);
        row.EditWaveformCommand.Execute(null);
        window.Settle();
        Screenshots.Save(window.CaptureRenderedFrame()!, $"waveform-{width}");
        Assert.True(window.Named<WaveformEditor>("WaveformOverlay").IsVisible);

        // Esc leaves everything as it was.
        var text = window.Named<TextBox>("WaveformText");
        text.Text = "PULSE(0 2 0 1u 1u 1m 2m)";
        text.Focus();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(window.Inspector.Waveform.IsOpen);
        Assert.Equal(source, Source());

        row.EditWaveformCommand.Execute(null);
        window.Settle();
        text.Text = "PULSE(0 2 0 1u 1u 1m 2m)";
        text.Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.False(window.Inspector.Waveform.IsOpen);
        Assert.Equal("PULSE(0 2 0 1u 1u 1m 2m)", Source().Properties["value"]);
        window.Editor.Session.Undo();
        Assert.Equal(source.Properties["value"], Source().Properties["value"]);
        window.Close();

        ComponentInstance Source() => window.Editor.Sheet!.Objects.Values.OfType<ComponentInstance>().Single(c => c.Designator == "V1");
    });
}
