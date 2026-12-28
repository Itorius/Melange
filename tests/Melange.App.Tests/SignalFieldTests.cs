using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Melange.Analysis;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

/// <summary>Fields that name signals: suggestions while typing, picking on the schematic, and the tabs they are in.</summary>
public sealed class SignalFieldTests : IDisposable
{
    private static readonly string[] Names = ["V(out)", "V(in)", "V(X1:mid)", "V(N001)", "I(R1)", "I(Rout)"];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("V(o|", "V(out)|")]
    [InlineData("v(O|", "V(out)|")]
    [InlineData("V(o|ut", "V(out)|")]
    [InlineData("V(i|xx)+1", "V(in)|+1")]
    [InlineData("db(V(o|", "db(V(out)|")]
    [InlineData("db(V(out)/V(i|))", "db(V(out)/V(in)|)")]
    [InlineData("V(out,i|", "V(out,in)|")]
    [InlineData("2*ou|", "2*V(out)|")]
    [InlineData("R1|", "I(R1)|")]
    [InlineData("mid|", "V(X1:mid)|")]
    [InlineData("integ(I(r|", "integ(I(R1)|")]
    [InlineData("sq|", "sqrt(|")]
    [InlineData("V|", "V(out)|")]
    public void The_first_suggestion_completes_what_was_typed(string typed, string expected)
    {
        var caret = typed.IndexOf('|', StringComparison.Ordinal);
        var text = typed.Remove(caret, 1);
        var completion = Completion.Of(text, caret, Names, ["sqrt", "db", "integ"]);
        var (applied, at) = completion.Apply(text, completion.Items[0]);
        Assert.Equal(expected, applied.Insert(at, "|"));
    }

    [Theory]
    [InlineData("V(out)|")]
    [InlineData("V(out|)")]
    [InlineData("1k|")]
    [InlineData("2.5|")]
    [InlineData("V(zz|")]
    [InlineData("V(out)+|")]
    [InlineData("|")]
    [InlineData("d|b(V(out))")]
    public void Nothing_is_suggested_for_a_whole_name_a_number_or_an_unknown_one(string typed)
    {
        var caret = typed.IndexOf('|', StringComparison.Ordinal);
        Assert.Empty(Completion.Of(typed.Remove(caret, 1), caret, Names, ["sqrt", "db"]).Items);
    }

    [Fact]
    public void Asking_for_the_list_in_an_empty_field_gives_every_name() =>
        Assert.Equal(Names, Completion.Of("", 0, Names, [], all: true).Items);

    [Fact]
    public void Names_come_from_the_schematic_before_any_run_and_fit_the_field()
    {
        var (session, _) = RcProject.Create(_folder);
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic(), session);
        var signals = new SchematicSignals(editor);
        Assert.Equal(["V(out)", "V(N001)", "I(C1)", "I(R1)", "I(V1)"], signals.Names(SignalUse.Signal));
        Assert.Equal(["V(out)", "V(N001)"], signals.Names(SignalUse.Voltage));
        Assert.Equal(["V1", "temp"], signals.Names(SignalUse.Source));

        editor.Apply(new AddObjects(editor.Sheet!.Id, [new Directive(ObjectId.NewId(), new GridPoint(300, 300), ".param Rload=1k gain={2*x}\n.tran 1m")]));
        Assert.Equal(["gain", "Rload"], signals.Names(SignalUse.Parameter));

        // A noise analysis has totals and what the parts add instead of voltages and currents.
        var profile = session.ActiveProfile!;
        session.Execute(new UpdateProfile(profile.Name, profile with { Analysis = new Noise("V(out)", "V1", AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e3)) }));
        Assert.Equal(["V(onoise)", "V(inoise)", "V(R1)"], signals.Names(SignalUse.Signal));
    }

    [Fact]
    public void The_summary_says_what_will_run()
    {
        const string start = "Transient, 10 ms";
        var profile = new SimulationProfile("a", new Tran(new Time(10e-3)));
        Assert.Equal(start, SimulationPaneViewModel.SummaryOf(profile));
        profile = profile with { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "R1", [1, 2, 3, 4, 5])] };
        Assert.Equal($"{start}, 5 values of R1 = 5 runs", SimulationPaneViewModel.SummaryOf(profile));
        profile = profile with { Tolerance = new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = 9 } };
        Assert.Equal($"{start}, 5 values of R1, 10 tolerance runs = 50 runs", SimulationPaneViewModel.SummaryOf(profile));
        Assert.Equal("AC, 1 Hz to 1 MHz", SimulationPaneViewModel.SummaryOf(new SimulationProfile("b", new Ac(AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e6)))));
    }

    [Fact]
    public Task A_measurement_is_filled_in_by_typing_or_by_clicking_the_schematic() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.Show();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        window.Commands.Execute(AppCommands.ShowSimulation);
        window.Simulation.AddMeasurementCommand.Execute(null);
        window.Named<TabControl>("Tabs").SelectedItem = window.Named<TabItem>("MeasureTab");
        window.Settle();
        Assert.Equal("Measure (1)", window.Named<TabItem>("MeasureTab").Header);

        var view = window.GetVisualDescendants().OfType<FieldView>().Single(f => f.IsEffectivelyVisible && f.DataContext is FieldViewModel { Key: "vector" });
        var box = view.Named<TextBox>("TypedText");
        box.Focus();
        box.SelectAll();
        window.KeyTextInput("V(o");
        window.Settle();
        Assert.Equal(["V(out)"], CompletionBehavior.ItemsOf(box));
        Screenshots.Save(window.CaptureRenderedFrame()!, "signal-suggestions");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.Settle();
        Assert.Equal("V(out)", box.Text);
        Assert.False(CompletionBehavior.IsOpen(box));

        // The target button, then R1 on the sheet: its current. What was selected stays selected.
        window.Editor.Selection = new HashSet<ObjectId> { r1.Id };
        Click(view.Named<Control>("PickButton"));
        var canvas = window.Named<SchematicCanvas>("Canvas");
        Assert.IsType<PickTool>(canvas.ActiveTool);
        Assert.True(((FieldViewModel)view.DataContext!).IsPicking);
        var ground = canvas.Sheet!.Objects.Values.OfType<ComponentInstance>().First(c => c.Designator == "G1").Position;
        ClickSheet(ground + new GridPoint(0, 8));
        Assert.IsType<PickTool>(canvas.ActiveTool);
        ClickSheet(r1.Position + new GridPoint(0, 32));
        Assert.Equal("I(R1)", box.Text);
        Assert.Equal("I(R1)", ((RangeMeasurement)window.Editor.Session.ActiveProfile!.Measurements.Single()).Vector);
        Assert.IsType<SelectTool>(canvas.ActiveTool);
        Assert.Equal([r1.Id], window.Editor.Selection);

        // Esc cancels and leaves the field as it was.
        Click(view.Named<Control>("PickButton"));
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.Settle();
        Assert.IsType<SelectTool>(canvas.ActiveTool);
        Assert.False(((FieldViewModel)view.DataContext!).IsPicking);
        Assert.Equal("I(R1)", box.Text);
        window.Close();

        void Click(Control control) => Press(control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value);

        void ClickSheet(GridPoint at) => Press(canvas.TranslatePoint(canvas.View.ToScreen(at), window)!.Value);

        void Press(Point at)
        {
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            window.Settle();
        }
    });
}
