using System.Numerics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Controls.Plotting;
using Melange.IO;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.Tests;

public sealed class NyquistViewTests
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Ac_results_switch_between_bode_and_nyquist(string theme) => Headless.RunAsync(async () =>
    {
        // A loop gain of 80 dB with three poles.
        var window = Open(Ac(f => 1e4 / (new Complex(1, f / 1e2) * new Complex(1, f / 1e6) * new Complex(1, f / 5e6))));
        window.RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var plot = window.Results.SelectedPlot!;
        await SettleAsync(window);
        var (bode, nyquist) = (window.Named<WaveformPlot>("Plot"), window.Named<NyquistPlot>("Nyquist"));
        Assert.True(bode.IsVisible && !nyquist.IsVisible);

        Assert.True(window.Commands.Execute(AppCommands.ToggleNyquist));
        Assert.True(window.Commands.Execute(AppCommands.ToggleCursors));
        await SettleAsync(window);
        Assert.True(!bode.IsVisible && nyquist.IsVisible);
        Assert.False(window.Named<Control>("LogXToggle").IsVisible);
        Assert.False(window.Named<Control>("StackedToggle").IsVisible);
        Assert.False(window.Commands.Execute(AppCommands.ToggleLogX));
        Assert.False(window.Commands.Execute(AppCommands.ToggleBodePanes));
        Assert.Equal(-1, nyquist.CriticalPoint);
        Assert.False(plot.HasCriticalNote);

        // The cursors are those of the Bode plot, and the margins stay beside it.
        Assert.Equal(bode.Cursor1, nyquist.Cursor1);
        Assert.Equal(6, nyquist.Readout.Count);
        Assert.Single(plot.Response);
        nyquist.Cursor2 = 1e6;
        Assert.Equal(1e6, bode.Cursor2);

        Assert.True(window.Named<Button>("CriticalPointButton").IsEffectivelyEnabled);
        Save(window, $"nyquist-{theme.ToLowerInvariant()}");
        Assert.True(window.Commands.Execute(AppCommands.ZoomToCriticalPoint));
        Assert.InRange(nyquist.RealRange.Span, 4, 20);
        await SettleAsync(window);
        Save(window, $"nyquist-critical-{theme.ToLowerInvariant()}");

        Assert.True(window.Commands.Execute(AppCommands.ZoomToFit));
        Assert.True(nyquist.RealRange.Span > 1e4);
        Assert.True(window.Commands.Execute(AppCommands.ToggleNyquist));
        Assert.True(bode.IsVisible && !nyquist.IsVisible);

        // From the Bode plot it goes straight there.
        Assert.True(window.Commands.Execute(AppCommands.ZoomToCriticalPoint));
        await SettleAsync(window);
        Assert.True(nyquist.IsVisible);
        Assert.InRange(nyquist.RealRange.Span, 4, 20);
        window.Close();
    });

    [Fact]
    public Task A_loop_gain_measured_inverted_is_judged_at_plus_one() => Headless.RunAsync(async () =>
    {
        var window = Open(Ac(f => -1e4 / (new Complex(1, f / 1e2) * new Complex(1, f / 1e6) * new Complex(1, f / 5e6))));
        var plot = window.Results.SelectedPlot!;
        plot.IsNyquist = true;
        await SettleAsync(window);

        Assert.Equal(1, window.Named<NyquistPlot>("Nyquist").CriticalPoint);
        Assert.True(window.Named<TextBlock>("CriticalNote").IsVisible);
        Assert.Contains(plot.CriticalNote, plot.PictureNotes);

        // The margins themselves are only listed with the cursors.
        Assert.Empty(plot.Response);
        window.Close();
    });

    [Fact]
    public Task Runs_of_a_tolerance_analysis_are_lines_and_not_a_band() => Headless.RunAsync(async () =>
    {
        const int runs = 20;
        var window = Open(Ac(f => 1e2 / (new Complex(1, f / 1e2) * new Complex(1, f / 1e5)), runs));
        var plot = window.Results.SelectedPlot!;
        await SettleAsync(window);
        Assert.True(plot.IsToleranceRun);
        Assert.True(window.Named<Control>("EveryRunToggle").IsVisible);

        plot.IsNyquist = true;
        await SettleAsync(window);
        Assert.False(window.Named<Control>("EveryRunToggle").IsVisible);
        Assert.Contains("on top", plot.SpreadText, StringComparison.Ordinal);
        Save(window, "nyquist-tolerance");
        window.Close();
    });

    [Fact]
    public Task The_next_run_and_the_saved_project_show_the_nyquist_plot_again() => Headless.RunAsync(async () =>
    {
        var folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var window = new MainWindow { Width = 1440, Height = 900 };
            window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
            var backend = new FakeBackend { Results = _ => Ac(f => 1 / new Complex(1, f)) };
            window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
            window.Show();
            Assert.Null(await window.OpenProjectAsync(RcProject.Create(folder).Session.Path!));
            await window.Run.RunCommand.ExecuteAsync(null);
            var first = window.Results.SelectedPlot!;
            first.IsNyquist = true;
            await SettleAsync(window);

            await window.Run.RunCommand.ExecuteAsync(null);
            await SettleAsync(window);
            Assert.NotSame(first, window.Results.SelectedPlot);
            Assert.True(window.Results.SelectedPlot!.ShowsNyquist);

            window.Editor.Session.Save(Path.Combine(folder, "saved.mproj"));
            Assert.Contains(ProjectStore.Load(Path.Combine(folder, "saved.mproj")).Project!.PlotLayouts.Values, l => l.Nyquist);
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public async Task Csv_of_a_nyquist_plot_has_real_and_imaginary_parts()
    {
        var plot = new PlotViewModel(Ac(f => 1 / new Complex(1, f)), new PyramidCache());
        plot.Find("V(out)")!.IsPlotted = true;
        await plot.Loaded;
        plot.IsNyquist = true;

        using var file = new MemoryStream();
        plot.PrepareCsv()(file);
        var lines = Encoding.UTF8.GetString(file.ToArray()).Split("\r\n");
        Assert.Equal("frequency (Hz),V(out) real (V),V(out) imaginary (V)", lines[0]);
        Assert.Equal("1,0.5,-0.5", lines[1]);
    }

    [Fact]
    public async Task Only_complex_results_have_a_nyquist_plot()
    {
        using var data = LTspiceTransient();
        var plot = new PlotViewModel(data.Plots[0], new PyramidCache()) { IsNyquist = true };
        await plot.Loaded;

        Assert.False(plot.ShowsNyquist);
        Assert.False(plot.ShowsBode);
    }

    private static Dataset LTspiceTransient() => Melange.Results.LTspice.LTspiceRawReader.Open(Fixtures.LTspice("tran.raw"));

    /// <summary>An AC result from 1 Hz to 100 MHz; with <paramref name="runs"/>, each has a slightly different gain.</summary>
    private static Plot Ac(Func<double, Complex> response, int runs = 1)
    {
        const int points = 401;
        var f = Enumerable.Range(0, points * runs).Select(i => Math.Pow(10, i % points / 50.0)).ToArray();
        var values = f.Select((x, i) => response(x) * (1 + (0.02 * (i / points % 7)))).ToArray();
        return new Plot("AC Analysis", AnalysisKind.Ac, new ResultVector("frequency", VectorKind.Frequency, new FakeBackend.Storage(f)),
            [new ResultVector("V(out)", VectorKind.Voltage, new ComplexStorage(values))],
            [.. Enumerable.Range(0, runs).Select(r => new StepRange(r, r * points, points, runs == 1 ? new Dictionary<string, double>() : new Dictionary<string, double> { [ToleranceRuns.RunParameter] = r }))],
            isComplex: true, isLogScale: true);
    }

    private static MainWindow Open(Plot plot)
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.Show();
        window.Results.OpenFile(new Dataset("x.raw", "t", [plot]));
        window.Results.SelectedPlot!.Find("V(out)")!.IsPlotted = true;
        return window;
    }

    private static async Task SettleAsync(MainWindow window)
    {
        await window.Results.SelectedPlot!.Loaded;
        window.Settle();
        await window.Results.SelectedPlot.Measured;
        window.Settle();
    }

    private static void Save(MainWindow window, string name)
    {
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, name);
    }

    private sealed class ComplexStorage(Complex[] values) : IVectorStorage
    {
        public int Length => values.Length;

        public bool IsComplex => true;

        public double GetReal(int index) => values[index].Real;

        public Complex GetComplex(int index) => values[index];
    }
}
