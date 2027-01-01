using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Melange.Analysis;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Controls.Plotting;
using Melange.Controls.Schematic;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Library.Sources;
using Melange.Results;
using Melange.Simulators.Ngspice;

namespace Melange.App.Tests;

public sealed class SParametersViewTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A third-order Butterworth low-pass at 100 MHz.</summary>
    private static Plot Result()
    {
        double[] f = [.. Enumerable.Range(0, 301).Select(i => 1e7 * Math.Pow(10, i / 150.0))];
        ResultVector Vector(string name, VectorKind kind, Func<Complex, Complex> value) => new(name, kind, new Values([.. f.Select(x => value(new Complex(0, x / 1e8)))]));
        static Complex Through(Complex s) => 1 / ((s + 1) * ((s * s) + s + 1));
        static Complex Back(Complex s) => -s * s * s * Through(s);
        return new Plot("SP Analysis", AnalysisKind.SParameters, new("frequency", VectorKind.Frequency, new Values([.. f.Select(x => new Complex(x, 0))])),
            [Vector("S11", VectorKind.Other, Back), Vector("S12", VectorKind.Other, Through), Vector("S21", VectorKind.Other, Through), Vector("S22", VectorKind.Other, Back)],
            [new StepRange(0, 0, f.Length, new Dictionary<string, double>())], isComplex: true, isLogScale: true);
    }

    [Fact]
    public Task The_filter_shows_what_passes_and_what_comes_back() => Headless.RunAsync(async () =>
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Fixtures.Root(), "samples", "rf-filter"), "*.m*", SearchOption.AllDirectories).Where(f => !f.Contains(".melange", StringComparison.Ordinal)))
        {
            var copy = Path.Combine(_folder, Path.GetRelativePath(Path.Combine(Fixtures.Root(), "samples", "rf-filter"), file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        var window = new MainWindow { Width = 1900, Height = 1000 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend { Dialect = new NgspiceDialect(), Results = _ => Result() }, FakeBackend.Installation));
        window.Show();
        Assert.Null(await window.OpenProjectAsync(Path.Combine(_folder, "rf-filter.mproj")));

        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.SParametersType);
        Assert.Equal(new SParameters(AcSweepType.Decade, 100, new Frequency(1e6), new Frequency(1e9)), window.Editor.Session.ActiveProfile!.Analysis);
        Assert.True(window.Simulation.CanMeasure);
        window.Simulation.AddMeasurementCommand.Execute(null);
        window.Simulation.AddGoalCommand.Execute(null);
        Assert.Equal(new RangeMeasurement("m1", RangeStatistic.Max, "S21"), Assert.Single(window.Editor.Session.ActiveProfile!.Measurements));
        Assert.Equal(new OptimizationGoal(GoalQuantity.UpperCutoff, "S21", GoalComparison.Equal, 100e6), Assert.Single(window.Editor.Session.ActiveProfile!.Optimization!.Goals));
        var signal = window.Simulation.Measurements[0].Fields.Single(f => f.Key == "vector");
        Assert.Equal(["S11", "S21", "S12", "S22", "dB(S11)"], signal.Signals!.Names(SignalUse.Signal).Take(5));
        Assert.False(signal.CanPick);

        await window.Run.RunCommand.ExecuteAsync(null);
        var plot = window.Results.SelectedPlot!;
        await plot.Loaded;
        window.Settle();
        Assert.Equal(["S11", "S21"], plot.Legend.Select(v => v.Name));

        plot.ExpressionText = "1/abs(S21)";
        plot.SubmitExpressionCommand.Execute(null);
        await plot.Loaded;
        window.Settle();
        Assert.Equal(3, plot.Legend.Count);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "s-parameters");
        }

        // In the complex plane they are a Smith chart, with the impedance under the cursor.
        Assert.True(window.Commands.Execute(AppCommands.ToggleNyquist));
        Assert.True(window.Commands.Execute(AppCommands.ToggleCursors));
        window.Settle();
        var chart = window.Named<NyquistPlot>("Nyquist");
        Assert.True(chart.IsVisible);
        Assert.NotNull(chart.Smith);
        Assert.False(window.Named<Control>("CriticalPointButton").IsVisible);
        Assert.False(window.Commands.Execute(AppCommands.ZoomToCriticalPoint));
        Assert.Contains(chart.Readout, r => r.Label == "Impedance at 1" && r.Value.EndsWith('Ω'));
        Assert.Equal("not in a Smith chart", plot.Legend.Single(v => v.Name.StartsWith('1')).AxisNote);
        Assert.Equal("S_mith chart", plot.ComplexPlaneName);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "smith-chart");
        }

        // The next ports of the sheet are the third and the fourth.
        var canvas = window.Named<SchematicCanvas>("Canvas");
        window.Editor.StartPlacing(new PartInfo("melange-basic", "rfport"));
        window.Settle();
        Click(window, canvas, new GridPoint(128, 256));
        Click(window, canvas, new GridPoint(256, 256));
        var ports = window.Editor.Sheet!.Components.Where(c => c.Definition.Name == "rfport").OrderBy(c => c.Designator);
        Assert.Equal(["V1 1", "V2 2", "V3 3", "V4 4"], ports.Select(c => $"{c.Designator} {c.Properties["number"]}"));
    });

    private static void Click(MainWindow window, SchematicCanvas canvas, GridPoint at)
    {
        var point = canvas.TranslatePoint(canvas.View.ToScreen(at), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        window.Settle();
    }

    private sealed class Values(Complex[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => true;

        public double GetReal(int index) => values[index].Real;

        public Complex GetComplex(int index) => values[index];
    }
}
