using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Melange.Analysis;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Core.Units;
using Melange.Schematic;

namespace Melange.App.Tests;

/// <summary>The Optimize tab of the Simulation pane.</summary>
public sealed class OptimizerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private async Task<(MainWindow Window, NotificationCenter Notifications)> OpenAsync(FakeBackend backend, ThemeVariant? variant = null)
    {
        var (session, _) = RcProject.Create(_folder);
        session.Execute(new AddProfile(new SimulationProfile("Bode", new Ac(AcSweepType.Decade, 50, new Frequency(1), new Frequency(1e8)))));
        session.SetActiveProfile("Bode");
        session.Save();
        var window = new MainWindow { Width = 1200, Height = 900, RequestedThemeVariant = variant };
        var notifications = new NotificationCenter();
        var vm = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: notifications);
        window.DataContext = vm;
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        await vm.OpenAsync(session.Path!);
        return (window, notifications);
    }

    private static void Type(FormViewModel form, string key, string text)
    {
        var field = form.Fields.Single(f => f.Key == key);
        field.Text = text;
        field.Commit();
    }

    private static string? Value(MainWindow window, string part) =>
        window.Editor.Session.Schematic.Sheets[0].Components.Single(c => c.Designator == part).Properties.GetValueOrDefault("value");

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Values_and_goals_are_set_up_found_and_applied(string variant) => Headless.RunAsync(async () =>
    {
        var (window, _) = await OpenAsync(new FakeBackend { Results = RcSolver.Solve }, variant == "Light" ? ThemeVariant.Light : ThemeVariant.Dark);
        var pane = window.Simulation;
        var optimizer = pane.Optimizer!;
        window.Commands.Execute(AppCommands.ShowSimulation);
        window.Settle();
        var view = window.GetVisualDescendants().OfType<SimulationPane>().Single();
        var tabs = view.FindControl<TabControl>("Tabs")!;
        tabs.SelectedItem = view.FindControl<TabItem>("OptimizeTab");
        window.Settle();
        Save("empty");
        Assert.True(tabs.Items.OfType<TabItem>().All(t => t.Bounds.Y == 0), $"The tabs wrap: {string.Join(", ", tabs.Items.OfType<TabItem>().Select(t => t.Bounds))} in {tabs.Bounds.Width}");
        Assert.False(optimizer.OptimizeCommand.CanExecute(null));

        pane.AddVariableCommand.Execute(null);
        Assert.Equal("Add a goal to reach.", Assert.Single(pane.OptimizationProblems));
        pane.AddVariableCommand.Execute(null);
        pane.AddGoalCommand.Execute(null);
        Type(pane.Goals[0], "target", "1k");
        Type(pane.Variables[0], "values", "E12");

        var settings = window.Editor.Session.ActiveProfile!.Optimization!;
        Assert.Equal(["C1", "R1"], settings.Variables.Select(v => v.Name));
        Assert.Equal(new OptimizationGoal(GoalQuantity.UpperCutoff, "V(out)", GoalComparison.Equal, 1e3), settings.Goals.Single());
        Assert.Empty(pane.OptimizationProblems);
        window.Settle();
        pane.AddMeasurementCommand.Execute(null);
        pane.AddSweepCommand.Execute(null);
        window.Settle();
        Assert.True(tabs.Items.OfType<TabItem>().All(t => t.Bounds.Y == 0), "The tabs wrap with counts.");
        Assert.Equal(["Analysis", "Repeat (1)", "Measure (1)", "Optimize"], tabs.Items.OfType<TabItem>().Select(t => t.Header));
        Assert.All(tabs.Items.OfType<TabItem>(), t => Assert.True(t.Bounds.Width >= t.DesiredSize.Width, $"{t.Header} is cut off."));
        Save("form");

        var before = window.Editor.Session.Schematic;
        optimizer.OptimizeCommand.Execute(null);
        Assert.True(optimizer.IsWorking);
        Assert.False(window.Run.RunCommand.CanExecute(null));
        await optimizer.Last!;

        Assert.Equal(before, window.Editor.Session.Schematic);
        Assert.True(optimizer is { IsWorking: false, HasResult: true, IsReached: true });
        Assert.Equal("Goal reached", optimizer.Title);
        Assert.StartsWith("Bode: goals reached after ", window.Run.LastRunText, StringComparison.Ordinal);
        window.Settle();
        Save("result");

        // Applied in one step, and undone in one.
        optimizer.ApplyCommand.Execute(null);
        Assert.Equal(EngineeringNotation.FormatSpice(optimizer.Values[1].After), Value(window, "R1"));
        Assert.False(optimizer.ApplyCommand.CanExecute(null));
        Assert.Equal("Applied", optimizer.ApplyText);
        Assert.True(window.Editor.Session.Undo());
        Assert.Equal("1k", Value(window, "R1"));
        Assert.True(optimizer.ApplyCommand.CanExecute(null));

        // The result belongs to its profile.
        pane.ActiveProfile = "Transient";
        Assert.False(optimizer.HasResult);
        pane.ActiveProfile = "Bode";
        Assert.True(optimizer.HasResult);
        window.Close();

        void Save(string what)
        {
            using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
            Screenshots.Save(frame, $"optimizer-{what}-{variant.ToLowerInvariant()}");
        }
    });

    [Fact]
    public Task A_circuit_that_fails_says_why() => Headless.RunAsync(async () =>
    {
        var (window, notifications) = await OpenAsync(new FakeBackend { ErrorLine = 2 });
        var pane = window.Simulation;
        pane.AddVariableCommand.Execute(null);
        pane.AddGoalCommand.Execute(null);

        pane.Optimizer!.OptimizeCommand.Execute(null);
        await pane.Optimizer.Last!;

        Assert.Equal("Could not optimize", pane.Optimizer.Title);
        Assert.NotEmpty(pane.Optimizer.Errors);
        Assert.False(pane.Optimizer.HasValues);
        Assert.Contains(notifications.History, n => n.Title == "Bode could not be optimized");
        window.Close();
    });

    [Fact]
    public Task It_can_be_stopped() => Headless.RunAsync(async () =>
    {
        var (window, _) = await OpenAsync(new FakeBackend { Hang = true });
        var pane = window.Simulation;
        pane.AddVariableCommand.Execute(null);
        pane.AddGoalCommand.Execute(null);
        var started = new TaskCompletionSource();
        window.Run.Runs.StateChanged += (_, _) => started.TrySetResult();

        pane.Optimizer!.OptimizeCommand.Execute(null);
        await started.Task;
        Assert.StartsWith("Optimizing Bode on ", window.Run.Status, StringComparison.Ordinal);
        window.Settle();
        pane.Optimizer.StopCommand.Execute(null);
        await pane.Optimizer.Last!;

        Assert.Equal("Stopped before it found better values", pane.Optimizer.Title);
        Assert.False(window.Run.IsRunning);
        window.Close();
    });

    [Fact]
    public void A_goal_shows_the_fields_it_needs()
    {
        var goal = new OptimizationGoal(GoalQuantity.UpperCutoff, "V(out)", GoalComparison.Equal, 10e3);
        var form = new OptimizationGoalFormViewModel(goal);
        Assert.Equal(goal, form.Build());

        Type(form, "quantity", "Gain at");
        Assert.Equal(["quantity", "of", "at", "comparison", "target", "within"], form.Fields.Select(f => f.Key));
        Assert.Equal(new OptimizationGoal(GoalQuantity.GainAt, "V(out)", GoalComparison.Equal, 0) { At = 1e3 }, form.Build());

        Type(form, "comparison", "At least");
        Type(form, "target", "-3");
        Assert.DoesNotContain(form.Fields, f => f.Key == "within");
        Type(form, "quantity", "Peak gain");
        Assert.Equal(new OptimizationGoal(GoalQuantity.PeakGain, "V(out)", GoalComparison.AtLeast, -3), form.Build());

        Type(form, "quantity", "Measurement");
        Assert.Equal(new OptimizationGoal(GoalQuantity.Measurement, "m1", GoalComparison.AtLeast, 1), form.Build());
        Type(form, "quantity", "Phase margin");
        Assert.Equal(new OptimizationGoal(GoalQuantity.PhaseMargin, "V(out)", GoalComparison.AtLeast, 60), form.Build());

        foreach (var quantity in Enum.GetValues<GoalQuantity>())
        {
            var every = new OptimizationGoal(quantity, "x", GoalComparison.AtMost, 2) { At = quantity == GoalQuantity.GainAt ? 50 : null };
            Assert.Equal(every, new OptimizationGoalFormViewModel(every).Build());
        }

        var variable = new OptimizationVariable("C1", 1e-9, 1e-6, PreferredValues.E24);
        Assert.Equal(variable, new OptimizationVariableFormViewModel(variable).Build());
    }

    [Fact]
    public Task Parts_with_a_number_and_parameters_are_suggested_and_picked() => Headless.RunAsync(async () =>
    {
        var (window, _) = await OpenAsync(new FakeBackend());
        var signals = new SchematicSignals(window.Editor);
        Assert.Equal(["C1", "R1"], signals.Names(SignalUse.Adjustable));
        var r1 = window.Editor.Session.Schematic.Sheets[0].Components.Single(c => c.Designator == "R1").Id;
        Assert.Equal("R1", signals.NameOf(r1, SignalUse.Adjustable));

        window.Editor.Session.Execute(new Schematic.Editing.SetProperty(window.Editor.Session.Schematic.Sheets[0].Id, r1, "value", "{Rs}"));
        window.Editor.Session.Execute(new Schematic.Editing.AddObjects(window.Editor.Session.Schematic.Sheets[0].Id, [new Directive(Core.ObjectId.NewId(), Core.Geometry.GridPoint.Origin, ".param Rs=2k Rd={2*Rs}")]));
        Assert.Equal(["C1", "Rs"], signals.Names(SignalUse.Adjustable));
        Assert.Null(signals.NameOf(r1, SignalUse.Adjustable));
        window.Close();
    });
}
