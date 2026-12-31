using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.Analysis;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.Shell;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Library.Sources;

namespace Melange.App.Tests;

public sealed class SimulationPaneTests
{
    private static (SchematicEditorViewModel Editor, SimulationPaneViewModel Pane) NewPane()
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        return (editor, new SimulationPaneViewModel(editor));
    }

    private static FieldViewModel Field(FormViewModel form, string label) => form.Fields.Single(f => f.Label.StartsWith(label, StringComparison.Ordinal));

    private static void Type(FieldViewModel field, string text)
    {
        field.Text = text;
        field.Commit();
    }

    [Fact]
    public void A_new_project_has_no_profile_until_one_is_added()
    {
        var (editor, pane) = NewPane();
        Assert.True(pane.HasNoProfile);
        Assert.Empty(pane.Profiles);

        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);

        var profile = Assert.Single(editor.Session.Project.Profiles);
        Assert.IsType<Tran>(profile.Analysis);
        Assert.Equal(profile.Name, pane.ActiveProfile);
        Assert.Equal(profile.Name, editor.Session.ActiveProfile?.Name);
        Assert.True(pane.HasProfile);
        Assert.Equal("Transient", pane.Analysis!.Type);
    }

    [Theory]
    [InlineData(AnalysisFormViewModel.NoiseType)]
    [InlineData(AnalysisFormViewModel.AcType)]
    public void Frequencies_can_be_a_list(string type)
    {
        var (editor, pane) = NewPane();
        pane.AddProfileCommand.Execute(type);
        var form = pane.Analysis!;
        if (type == AnalysisFormViewModel.NoiseType)
        {
            Type(Field(form, "Output"), "V(a)");
        }

        Field(form, "Sweep").Text = "List";
        Type(form.Fields.Single(f => f.Key == "frequencies"), "10k, 60");

        Melange.Core.Units.Frequency[] listed = [new(60), new(10e3)];
        SimulationAnalysis expected = type == AnalysisFormViewModel.NoiseType ? Noise.List("V(a)", "V1", listed) : Ac.List(listed);
        Assert.Equal(expected, editor.Session.ActiveProfile!.Analysis);
        Assert.Equal(expected, new AnalysisFormViewModel(expected).Build());

        // Going back finds the old settings.
        Field(form, "Sweep").Text = "Octave";
        Assert.Equal(AcSweepType.Octave, editor.Session.ActiveProfile.Analysis is Ac ac ? ac.Sweep : ((Noise)editor.Session.ActiveProfile.Analysis).Sweep);
        Assert.Equal("100", Field(form, "Points").Text);
    }

    [Fact]
    public void Startup_is_a_toggle_that_keeps_the_other_settings()
    {
        var (editor, pane) = NewPane();
        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        var startup = Field(pane.Analysis!, "Ramp the sources up from zero (startup)");
        Assert.Equal("false", startup.Text);

        startup.Text = "true";

        Assert.Equal(new Tran(new Core.Units.Time(10e-3), Startup: true), editor.Session.ActiveProfile!.Analysis);
        Assert.Equal("true", new AnalysisFormViewModel(editor.Session.ActiveProfile.Analysis).Fields.Single(f => f.Key == "startup").Text);
    }

    [Fact]
    public void Tolerance_runs_are_a_choice_with_their_settings()
    {
        var (editor, pane) = NewPane();
        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        Assert.Null(editor.Session.ActiveProfile!.Tolerance);
        var form = pane.Tolerance!;
        Assert.True(form.IsOff);
        Assert.Single(form.Fields);

        Field(form, "Vary").Text = ToleranceFormViewModel.MonteCarlo;
        Assert.Equal(new ToleranceSettings(ToleranceMode.MonteCarlo), editor.Session.ActiveProfile.Tolerance);
        Type(Field(form, "Runs"), "250");
        Type(Field(form, "Seed"), "9");
        Field(form, "Spread").Text = "Normal";
        Type(Field(form, "Resistors"), "0.1");
        Type(Field(form, "Inductors"), "");
        var expected = new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = 250, Seed = 9, Distribution = ToleranceDistribution.Normal, Resistors = 0.1, Inductors = null };
        Assert.Equal(expected, editor.Session.ActiveProfile.Tolerance);

        // Worst case has no number of runs, and going back finds the old one.
        Field(form, "Vary").Text = ToleranceFormViewModel.WorstCase;
        Assert.Equal(expected with { Mode = ToleranceMode.WorstCase }, editor.Session.ActiveProfile.Tolerance);
        Assert.DoesNotContain(form.Fields, f => f.Label == "Runs");
        Field(form, "Vary").Text = ToleranceFormViewModel.MonteCarlo;
        Assert.Equal(expected, editor.Session.ActiveProfile.Tolerance);

        Type(Field(form, "Runs"), "5000");
        Assert.Contains(pane.Problems, p => p.Contains("1,000", StringComparison.Ordinal));
        Field(form, "Vary").Text = ToleranceFormViewModel.Off;
        Assert.Null(editor.Session.ActiveProfile.Tolerance);
        Assert.Empty(pane.Problems);
    }

    [Fact]
    public void A_typed_setting_is_one_undo_step_and_undo_shows_the_old_value()
    {
        var (editor, pane) = NewPane();
        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);

        Type(Field(pane.Analysis!, "Stop time"), "5m");
        Type(Field(pane.Analysis!, "Largest step"), "1u");

        var tran = Assert.IsType<Tran>(editor.Session.ActiveProfile!.Analysis);
        Assert.Equal(5e-3, tran.Stop.Value, 12);
        Assert.Equal(1e-6, tran.MaxStep!.Value.Value, 12);

        editor.Undo();
        tran = Assert.IsType<Tran>(editor.Session.ActiveProfile!.Analysis);
        Assert.Equal(10e-3, tran.Stop.Value, 12);
        Assert.Null(tran.MaxStep);
        Assert.Equal("10m", Field(pane.Analysis!, "Stop time").Text);
    }

    [Fact]
    public void A_bad_value_is_flagged_and_not_applied()
    {
        var (editor, pane) = NewPane();
        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        var before = editor.Session.ActiveProfile;

        var stop = Field(pane.Analysis!, "Stop time");
        Type(stop, "soon");

        Assert.True(stop.HasError);
        Assert.Same(before, editor.Session.ActiveProfile);

        stop.Revert();
        Assert.False(stop.HasError);
        Assert.Equal("10m", stop.Text);
    }

    [Fact]
    public void Changing_the_analysis_type_reshapes_the_form()
    {
        var (editor, pane) = NewPane();
        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);

        pane.Analysis!.Type = AnalysisFormViewModel.AcType;

        Assert.IsType<Ac>(editor.Session.ActiveProfile!.Analysis);
        Assert.Contains(pane.Analysis.Fields, f => f.Label.StartsWith("Stop frequency", StringComparison.Ordinal));
        Type(Field(pane.Analysis, "Stop frequency"), "10M");
        Assert.Equal(10e6, Assert.IsType<Ac>(editor.Session.ActiveProfile!.Analysis).Stop.Value, 3);
    }

    [Fact]
    public void Sweeps_and_measurements_are_forms_too()
    {
        var (editor, pane) = NewPane();
        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);

        pane.AddSweepCommand.Execute(null);
        pane.AddMeasurementCommand.Execute(null);
        var sweep = Assert.Single(pane.Sweeps);
        var measurement = Assert.Single(pane.Measurements);
        Assert.Single(editor.Session.ActiveProfile!.Sweeps);
        Assert.Single(editor.Session.ActiveProfile!.Measurements);

        Type(Field(sweep, "Name"), "Rload");
        Type(Field(sweep, "List"), "1k 10k 100k");
        var stepped = Assert.Single(editor.Session.ActiveProfile!.Sweeps);
        Assert.Equal("Rload", stepped.Target);
        Assert.Equal([1e3, 10e3, 100e3], stepped.Values);

        Field(measurement, "Measure").Text = MeasurementFormViewModel.ValueWhen;
        Assert.Contains(measurement.Fields, f => f.Label.StartsWith("When", StringComparison.Ordinal));
        Assert.IsType<ValueWhenMeasurement>(Assert.Single(editor.Session.ActiveProfile!.Measurements));

        pane.RemoveSweepCommand.Execute(sweep);
        Assert.Empty(editor.Session.ActiveProfile!.Sweeps);
        Assert.Empty(pane.Sweeps);

        editor.Undo();
        Assert.Single(pane.Sweeps);
        Assert.Equal("Rload", Field(pane.Sweeps[0], "Name").Text);
    }

    [Fact]
    public void Renaming_duplicating_and_deleting_keep_the_picked_profile_sensible()
    {
        var (editor, pane) = NewPane();
        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);

        Type(pane.Name!, "Step response");
        Assert.Null(pane.Error);
        Assert.False(pane.Name!.HasError, pane.Name.Interpreted);
        Assert.Equal("Step response", pane.ActiveProfile);
        Assert.Equal(["Step response"], pane.Profiles);

        pane.DuplicateProfileCommand.Execute(null);
        Assert.Equal(["Step response", "Step response copy"], pane.Profiles);
        Assert.Equal("Step response copy", pane.ActiveProfile);

        pane.ActiveProfile = "Step response";
        Assert.Equal("Step response", editor.Session.ActiveProfile!.Name);

        pane.DeleteProfileCommand.Execute(null);
        Assert.Equal(["Step response copy"], pane.Profiles);
        Assert.Equal("Step response copy", pane.ActiveProfile);
    }

    [Fact]
    public void Two_measurements_with_one_name_are_a_problem()
    {
        var (_, pane) = NewPane();
        pane.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        pane.AddMeasurementCommand.Execute(null);
        pane.AddMeasurementCommand.Execute(null);

        Type(Field(pane.Measurements[1], "Name"), "m1");

        Assert.NotEmpty(pane.Problems);
    }

    [Fact]
    public Task The_show_command_opens_the_pane_and_the_title_bar_picks_the_profile() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.AcType);
        window.Settle();

        Assert.True(window.Commands.Execute(AppCommands.ShowSimulation));
        window.Settle();
        Assert.True(window.Workbench.IsVisible(WorkbenchIds.Simulation));
        var pane = window.GetVisualDescendants().OfType<SimulationPane>().FirstOrDefault(p => p.IsEffectivelyVisible);
        Assert.NotNull(pane);
        Assert.Contains(pane.GetVisualDescendants().OfType<TextBox>(), box => box.Text == "1M" && box.IsEffectivelyVisible);

        var picker = window.FindControl<ComboBox>("TitleProfilePicker")!;
        Assert.True(picker.IsEffectivelyVisible);
        picker.SelectedItem = window.Simulation.Profiles[0];
        window.Settle();
        Assert.Equal(window.Simulation.Profiles[0], window.Editor.Session.ActiveProfile!.Name);
        Assert.Contains(pane.GetVisualDescendants().OfType<TextBox>(), box => box.Text == "10m" && box.IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public void A_project_runs_on_LTspice_until_another_simulator_is_picked_and_can_go_back()
    {
        var (editor, pane) = NewPane();
        var schematic = editor.Session.Schematic;
        var changed = new List<string?>();
        pane.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal("LTspice", pane.SimulatorName);
        Assert.Null(editor.Session.Project.PreferredSimulator);

        pane.SimulatorName = "ngspice";

        Assert.Equal("ngspice", editor.Session.Project.PreferredSimulator);
        Assert.False(pane.CanCompress);
        Assert.Contains(nameof(pane.SimulatorName), changed);
        Assert.True(editor.Session.IsDirty);

        pane.SimulatorName = "LTspice";

        Assert.Equal("ltspice", editor.Session.Project.PreferredSimulator);
        Assert.True(pane.CanCompress);
        Assert.Same(schematic, editor.Session.Schematic);
    }

    [Fact]
    public Task The_picker_shows_and_sets_the_simulator_that_run_looks_for() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        var asked = new List<string>();
        window.FindSimulator = (id, _) =>
        {
            asked.Add(id);
            return Task.FromResult(new SimulatorChoice(new FakeBackend(), null));
        };
        window.Show();
        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        window.Commands.Execute(AppCommands.ShowSimulation);
        window.Settle();
        var pane = window.GetVisualDescendants().OfType<SimulationPane>().First(p => p.IsEffectivelyVisible);
        var picker = pane.FindControl<ComboBox>("SimulatorPicker")!;
        Assert.Equal("LTspice", picker.SelectedItem);

        picker.SelectedItem = "ngspice";
        window.Settle();
        await window.LocateSimulator(TestContext.Current.CancellationToken);

        Assert.Equal("ngspice", window.Editor.Session.Project.PreferredSimulator);
        Assert.Equal(["ngspice"], asked);
        Assert.False(pane.FindControl<ContentControl>("CompressField")!.IsVisible);
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "simulation-pane-ngspice");
        window.Close();
    });

    [Theory]
    [InlineData(1200)]
    [InlineData(1000)]
    [InlineData(850)]
    public Task The_title_bar_shows_and_sets_the_simulator(int width) => Headless.RunAsync(() =>
    {
        var window = new MainWindow(AppCommands.CreateRegistry(), TitleBarLayout.Windows) { Width = width, Height = 700 };
        window.Show();
        window.Settle();
        var picker = window.Named<ComboBox>("TitleSimulatorPicker");
        Assert.False(picker.IsEffectivelyVisible);

        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        window.Settle();
        Assert.True(picker.IsEffectivelyVisible);
        Assert.Equal("LTspice", picker.SelectedItem);

        picker.SelectedItem = "ngspice";
        window.Settle();
        Assert.Equal("ngspice", window.Editor.Session.Project.PreferredSimulator);

        window.Simulation.SimulatorName = "LTspice";
        window.Settle();
        Assert.Equal("LTspice", picker.SelectedItem);

        // The search box gives up its words before anything goes under the caption buttons.
        var search = window.Named<Button>("SearchBox");
        Assert.Equal(width < 1200, search.Classes.Contains("narrow"));
        Assert.True(search.TranslatePoint(new(search.Bounds.Width, 0), window)!.Value.X <= width - 140);
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"title-bar-simulator-{width}");
        window.Close();
    });

    [Theory]
    [InlineData("ltspice", "LTspice")]
    [InlineData("ngspice", "ngspice")]
    [InlineData("qspice", "qspice")]
    [InlineData("", "")]
    public void A_simulator_is_called_by_its_name(string id, string name) => Assert.Equal(name, KnownSimulators.NameOf(id));
}
