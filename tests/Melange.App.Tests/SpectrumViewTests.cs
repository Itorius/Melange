using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Controls.Plotting;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.Tests;

public sealed class SpectrumViewTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>An amplifier that clips a little: 1 kHz with a 2nd and a 3rd harmonic.</summary>
    private static Plot Amplifier()
    {
        var t = Enumerable.Range(0, 8001).Select(i => i * 20e-3 / 8000).ToArray();
        static double W(double t, int n) => Math.Sin(2 * Math.PI * 1000 * n * t);
        return new Plot("Transient Analysis", AnalysisKind.Transient, new ResultVector("time", VectorKind.Time, new FakeBackend.Storage(t)),
        [
            new ResultVector("V(in)", VectorKind.Voltage, new FakeBackend.Storage([.. t.Select(x => 0.1 * W(x, 1))])),
            new ResultVector("V(out)", VectorKind.Voltage, new FakeBackend.Storage([.. t.Select(x => 2.5 + W(x, 1) + (0.03 * W(x, 2)) + (0.04 * W(x, 3)))])),
        ], [new StepRange(0, 0, t.Length, new Dictionary<string, double>())], isComplex: false);
    }

    private static MainWindow Window()
    {
        var window = new MainWindow { Width = 1900, Height = 1000 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend { Results = _ => Amplifier() }, FakeBackend.Installation));
        window.Show();
        return window;
    }

    private static async Task SettleAsync(MainWindow window)
    {
        // Showing a plot can start another measurement while one is going on; the last one counts.
        Task loaded, measured;
        do
        {
            var plot = window.Results.SelectedPlot!;
            await (loaded = plot.Loaded);
            await (measured = plot.Measured);
            window.Settle();
        }
        while (window.Results.SelectedPlot!.Loaded != loaded || window.Results.SelectedPlot.Measured != measured);
    }

    /// <summary>Waits until a plot has loaded and measured. Switching starts several loads, and the first can end after the last.</summary>
    private static async Task SettleAsync(PlotViewModel plot)
    {
        Task loaded, measured;
        do
        {
            await Task.Delay(1, TestContext.Current.CancellationToken);
            await (loaded = plot.Loaded);
            await (measured = plot.Measured);
        }
        while (!plot.CanGrow || plot.Loaded != loaded || plot.Measured != measured);
    }

    [Fact]
    public Task A_run_switches_to_its_spectrum_and_a_rerun_stays_there() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await window.Run.RunCommand.ExecuteAsync(null);
        await SettleAsync(window);

        var waveform = window.Results.SelectedPlot!;
        Assert.True(waveform.CanShowSpectrum);
        waveform.IsSpectrum = true;
        await SettleAsync(window);

        var spectrum = window.Results.SelectedPlot!;
        Assert.NotSame(waveform, spectrum);
        Assert.Same(waveform, window.Results.SelectedAnalysis);
        Assert.True(spectrum.IsSpectrum && spectrum.XLogarithmic);
        Assert.Equal(["V(out)"], spectrum.Legend.Select(v => v.Name));
        Assert.Equal(("Hz", "dB"), (spectrum.XUnit, spectrum.YUnit));
        var row = Assert.Single(spectrum.DistortionRows);
        Assert.Equal("5.00% (-26.0 dB)", row.Thd);
        Assert.Equal("1kHz", row.Fundamental);
        Assert.Equal("707.1mV RMS", row.Level);
        Assert.Equal("2.5V", row.Mean);
        Assert.StartsWith("2nd 3.00%   3rd 4.00%   4th 0", row.Harmonics.Replace('\u00A0', ' '), StringComparison.Ordinal);

        // The axes fit the spectrum, not the times the waveform had.
        var plot = window.GetVisualDescendants().OfType<ResultsView>().Single().GetVisualDescendants().OfType<WaveformPlot>().Single();
        Assert.Equal(50, plot.XRange.Min, 1e-6);
        Assert.True(plot.XRange.Max > 100e3);

        // A longer window changes the frequencies but not the traces.
        spectrum.Find("V(in)")!.IsPlotted = true;
        spectrum.SpectrumForm!.Fields.Single(f => f.Key == "window").Text = "Blackman-Harris";
        spectrum.SpectrumForm.Fields.Single(f => f.Key == "start").Text = "10m";
        spectrum.SpectrumForm.Fields.Single(f => f.Key == "start").Commit();
        await SettleAsync(window);
        var changed = window.Results.SelectedPlot!;
        Assert.Equal(["V(out)", "V(in)"], changed.Legend.Select(v => v.Name));
        Assert.Equal(100, changed.Plot.Scale![0], 1e-6);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "spectrum");
        }

        await window.Run.RunCommand.ExecuteAsync(null);
        await SettleAsync(window);
        var rerun = window.Results.SelectedPlot!;
        Assert.NotSame(changed, rerun);
        Assert.True(rerun.IsSpectrum);
        Assert.Equal(["V(out)", "V(in)"], rerun.Legend.Select(v => v.Name));
        Assert.Equal(10e-3, rerun.Spectrum!.Settings.Start);

        // Back to the waveform, through the command this time.
        Assert.True(window.Commands.Execute(Commands.AppCommands.ToggleSpectrum));
        await SettleAsync(window);
        Assert.False(window.Results.SelectedPlot!.IsSpectrum);
        Assert.Equal(["V(out)", "V(in)"], window.Results.SelectedPlot.Legend.Select(v => v.Name));
        Assert.Equal(20e-3, plot.XRange.Max, 1e-9);
        Assert.Null(window.Editor.Session.PlotLayoutOf("Transient")!.Spectrum);
        window.Close();
    });

    [Fact]
    public Task The_spectrum_is_saved_with_the_project() => Headless.RunAsync(async () =>
    {
        var window = Window();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await window.Run.RunCommand.ExecuteAsync(null);
        await SettleAsync(window);
        window.Results.SelectedPlot!.IsSpectrum = true;
        await SettleAsync(window);
        window.Results.SelectedPlot.XLogarithmic = false;
        window.Editor.Session.Save();
        window.Close();

        var reopened = Window();
        Assert.Null(await reopened.OpenProjectAsync(session.Path!));
        await reopened.Run.RunCommand.ExecuteAsync(null);
        await SettleAsync(reopened);
        Assert.True(reopened.Results.SelectedPlot!.IsSpectrum);
        Assert.False(reopened.Results.SelectedPlot.XLogarithmic);
        reopened.Close();
    });

    [Fact]
    public Task Expressions_are_worked_out_before_the_transform() => Headless.RunAsync(async () =>
    {
        var waveform = new PlotViewModel(Amplifier(), new PyramidCache());
        waveform.ExpressionText = "V(out)-V(in)*10";
        waveform.SubmitExpressionCommand.Execute(null);
        PlotViewModel? spectrum = null;
        waveform.Replaced += (_, other) => spectrum = other;
        waveform.IsSpectrum = true;
        await SettleAsync(spectrum!);

        // The fundamental cancels, which it would not do in decibels.
        Assert.Equal(["V(out)-V(in)*10"], spectrum!.Expressions);
        Assert.Equal("3kHz", Assert.Single(spectrum.DistortionRows).Fundamental);

        spectrum.ExpressionText = "V(in)*2";
        spectrum.SubmitExpressionCommand.Execute(null);
        await SettleAsync(spectrum);
        var level = spectrum.Find("V(in)*2")!.Vector;
        Assert.Equal(20 * Math.Log10(0.2 / Math.Sqrt(2)), level.ToArray().Max(), 1e-3);

        spectrum.IsSpectrum = false;
        Assert.Equal(["V(out)-V(in)*10", "V(in)*2"], waveform.Expressions);
    });

    [Fact]
    public async Task A_range_without_results_is_reported()
    {
        var waveform = new PlotViewModel(Amplifier(), new PyramidCache());
        waveform.PlotDefault();
        var spectrum = waveform.ShowSpectrum(new Melange.Results.Spectra.SpectrumSettings(Start: 5));
        spectrum.CopyTraces(waveform);
        await spectrum.Loaded;
        Assert.Equal("There are no results in this time range.", spectrum.SpectrumForm!.Problem);
        Assert.NotEmpty(spectrum.Traces);
    }

    [Fact]
    public void Only_a_transient_switches()
    {
        using var data = Melange.Results.LTspice.LTspiceRawReader.Open(Fixtures.LTspice("ac.raw"));
        var plot = new PlotViewModel(data.Plots[0], new PyramidCache());
        Assert.False(plot.CanShowSpectrum);
        plot.Replaced += (_, _) => Assert.Fail("There is nothing to switch to.");
        plot.IsSpectrum = true;
        Assert.False(plot.IsSpectrum);
    }
}
