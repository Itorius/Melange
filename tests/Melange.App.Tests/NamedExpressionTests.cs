using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Core;
using Melange.IO;
using Melange.Results;

namespace Melange.App.Tests;

/// <summary>Expressions with a name: shown by it, used by others, and shared by the project's profiles.</summary>
public sealed class NamedExpressionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private async Task<MainWindow> WindowAsync()
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend { WithCurrent = true }, FakeBackend.Installation));
        window.Show();
        Assert.Null(await window.OpenProjectAsync(RcProject.Create(_folder).Session.Path!));
        await RunAsync(window);
        return window;
    }

    private static async Task RunAsync(MainWindow window)
    {
        await window.Run.RunCommand.ExecuteAsync(null);
        await window.Results.SelectedPlot!.Loaded;
        window.Settle();
    }

    private static async Task AddAsync(PlotViewModel plot, string text)
    {
        plot.ExpressionText = text;
        plot.SubmitExpressionCommand.Execute(null);
        await plot.Loaded;
    }

    private static double Last(PlotViewModel plot, string name)
    {
        var vector = plot.Find(name)!.Vector;
        return vector[vector.Length - 1];
    }

    [Fact]
    public Task Renaming_a_net_carries_the_results_and_the_next_run_along() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend { WithCurrent = true, MoreVectors = ["V(in)"] };
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        Assert.Null(await window.OpenProjectAsync(RcProject.Create(_folder).Session.Path!));
        await RunAsync(window);
        var plot = window.Results.SelectedPlot!;
        await AddAsync(plot, "gain = V(out)/2");
        await AddAsync(plot, "3*V(out)");
        var colors = plot.Legend.Select(v => v.Color).ToList();
        var end = Last(plot, "gain");
        var editor = window.Editor;
        var label = editor.Sheet!.Labels.Single();

        editor.Selection = new HashSet<ObjectId> { label.Id };
        window.Inspector.LabelName = "vout";
        window.Inspector.CommitLabelName();
        await plot.Loaded;
        window.Settle();
        Assert.Null(editor.Error);
        Assert.Equal(["V(vout)", "gain", "3*V(vout)"], plot.Legend.Select(v => v.DisplayName));
        Assert.Equal(colors, plot.Legend.Select(v => v.Color));
        Assert.Equal(["V(vout)", "gain", "3*V(vout)"], plot.Traces.Select(t => t.Label));
        Assert.All(plot.Legend, v => Assert.Null(v.Problem));
        Assert.Equal(end, Last(plot, "gain"), 9);
        Assert.Equal("V(vout)/2", editor.Session.Project.Expressions.Single().Formula);
        Assert.Equal(["V(vout)", "gain", "3*V(vout)"], editor.Session.PlotLayoutOf("Transient")!.Vectors);
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "net-renamed");

        // Plotting more saves the new names, not those of the run.
        plot.Find("I(R1)")!.IsPlotted = true;
        await plot.Loaded;
        Assert.Equal(["V(vout)", "gain", "3*V(vout)", "I(R1)"], editor.Session.PlotLayoutOf("Transient")!.Vectors);

        // A part's current as well.
        editor.Selection = new HashSet<ObjectId> { editor.Sheet!.Components.Single(c => c.Designator == "R1").Id };
        window.Inspector.Designator = "Rs";
        window.Inspector.CommitDesignator();
        await plot.Loaded;
        Assert.Equal(["V(vout)", "gain", "3*V(vout)", "I(Rs)"], plot.Legend.Select(v => v.DisplayName));
        Assert.Equal(["V(vout)", "gain", "3*V(vout)", "I(Rs)"], editor.Session.PlotLayoutOf("Transient")!.Vectors);
        editor.Undo();

        editor.Undo();
        await plot.Loaded;
        Assert.Equal(["V(out)", "gain", "3*V(out)", "I(R1)"], plot.Legend.Select(v => v.DisplayName));
        Assert.Equal("V(out)/2", editor.Session.Project.Expressions.Single().Formula);
        editor.Redo();
        await plot.Loaded;

        // The simulator uses the new name from now on.
        backend.Results = _ => new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new Values([0, 1])),
            [new ResultVector("V(vout)", VectorKind.Voltage, new Values([0, 8]))], [new StepRange(0, 0, 2, new Dictionary<string, double>())], false);
        await RunAsync(window);
        var next = window.Results.SelectedPlot!;
        Assert.NotSame(plot, next);
        Assert.Equal(["V(vout)", "gain", "3*V(vout)"], next.Legend.Select(v => v.DisplayName));
        Assert.Equal(4, Last(next, "gain"), 9);
        window.Close();
    });

    private sealed class Values(double[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => false;

        public double GetReal(int index) => values[index];

        public System.Numerics.Complex GetComplex(int index) => values[index];
    }

    [Fact]
    public Task A_name_stands_for_its_formula_in_the_plot_and_in_other_expressions() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        var plot = window.Results.SelectedPlot!;
        var end = Last(plot, "V(out)");
        await AddAsync(plot, "twice = 2*V(out)");
        await AddAsync(plot, "more = twice + 1");
        await AddAsync(plot, "twice*3");
        Assert.Null(plot.ExpressionProblem);
        Assert.Equal(["V(out)", "twice", "more", "twice*3"], plot.Legend.Select(v => v.DisplayName));
        Assert.Contains(plot.Traces, t => t.Label == "twice");
        Assert.Equal("twice = 2*V(out)", plot.Find("twice")!.Tip);
        Assert.Equal(["V(out)"], plot.Find("more")!.References);
        Assert.Equal((2 * end) + 1, Last(plot, "more"), 9);
        Assert.Equal(["twice"], plot.Complete("tw", 2, false).Items);

        // A new meaning reaches everything that uses the name.
        plot.EditExpressionCommand.Execute(plot.Find("twice"));
        Assert.Equal("twice = 2*V(out)", plot.ExpressionText);
        await AddAsync(plot, "twice = 4*V(out)");
        Assert.Equal((4 * end) + 1, Last(plot, "more"), 9);
        Assert.Equal(12 * end, Last(plot, "twice*3"), 9);

        // So does another name.
        plot.EditExpressionCommand.Execute(plot.Find("twice"));
        await AddAsync(plot, "four = 4*V(out)");
        Assert.Equal(["four = 4*V(out)", "more = four + 1"], plot.Expressions.Where(e => e.Contains('=', StringComparison.Ordinal)).Order());
        Assert.Equal((4 * end) + 1, Last(plot, "more"), 9);
        Assert.Null(plot.Find("more")!.Problem);
        Assert.Contains("four", plot.Legend.Select(v => v.DisplayName));

        foreach (var (text, why) in new[]
        {
            ("four = 2*more", "four cannot be worked out from itself."),
            ("pi = 3", "pi already means something in an expression. Choose another name."),
            ("db = 3", "db is a function. Choose another name."),
        })
        {
            await AddAsync(plot, text);
            Assert.Equal(why, plot.ExpressionProblem);
            Assert.Equal(text, plot.ExpressionText);
        }

        // Without the name, what uses it says so.
        plot.RemoveExpressionCommand.Execute(plot.Find("four"));
        Assert.Equal("'four' is not a vector, a constant or a function.", plot.Find("more")!.Problem);
        window.Close();
    });

    [Fact]
    public Task Names_belong_to_the_project_and_every_profile_has_them() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        var first = window.Results.SelectedPlot!;
        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.TranType);
        await RunAsync(window);
        var second = window.Results.SelectedPlot!;
        Assert.NotSame(first, second);
        await AddAsync(second, "twice = 2*V(out)");
        await AddAsync(second, "3*V(out)");
        Assert.Equal([new NamedExpression("twice", "2*V(out)")], window.Editor.Session.Project.Expressions);
        Assert.Equal(["twice = 2*V(out)"], first.Expressions);
        first.Find("twice")!.IsPlotted = true;

        second.EditExpressionCommand.Execute(second.Find("twice"));
        await AddAsync(second, "double = 2*V(out)");
        Assert.Equal(["double = 2*V(out)"], first.Expressions);
        Assert.Contains("double", first.Legend.Select(v => v.DisplayName));

        // A run and a saved project keep them, and the traces.
        await RunAsync(window);
        Assert.Contains("double", window.Results.SelectedPlot!.Legend.Select(v => v.DisplayName));
        window.Editor.Session.Save(Path.Combine(_folder, "saved.mproj"));
        var loaded = ProjectStore.Load(Path.Combine(_folder, "saved.mproj")).Project!;
        Assert.Equal([new NamedExpression("double", "2*V(out)")], loaded.Expressions);
        Assert.Contains(loaded.PlotLayouts.Values, l => l.Vectors.Contains("double") && l.Expressions.SequenceEqual(["3*V(out)"]));
        window.Close();
    });

    [Fact]
    public Task A_voltage_and_a_current_share_a_plot_with_an_axis_each() => Headless.RunAsync(async () =>
    {
        var window = await WindowAsync();
        var plot = window.Results.SelectedPlot!;
        plot.Find("I(R1)")!.IsPlotted = true;
        await plot.Loaded;
        window.Settle();
        Screenshots.Save(window.CaptureRenderedFrame()!, "two-axes");
        var control = window.Named<Controls.Plotting.WaveformPlot>("Plot");
        Assert.True(control.HasRightAxis);
        Assert.False(control.IsStacked);
        await AddAsync(plot, "power = V(out)*I(R1)");
        window.Settle();
        Screenshots.Save(window.CaptureRenderedFrame()!, "three-units");
        Assert.NotNull(control.BelowPlotArea);
        window.Close();
    });
}
