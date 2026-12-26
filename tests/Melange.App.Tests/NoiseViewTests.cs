using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Melange.Analysis;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Core.Units;
using Melange.Results;

namespace Melange.App.Tests;

public sealed class NoiseViewTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>The noise of the RC project: R1 alone adds some, with a little from a second part.</summary>
    private static Plot Noise()
    {
        var f = Enumerable.Range(0, 101).Select(i => Math.Pow(10, 1 + (i / 25.0))).ToArray();
        ResultVector Density(string name, Func<double, double> value) => new(name, VectorKind.Other, new FakeBackend.Storage([.. f.Select(value)]), "V/√Hz");
        static double Filter(double f) => 1 / Math.Sqrt(1 + Math.Pow(f / 159, 2));
        return new Plot("Noise Spectral Density", AnalysisKind.Noise, new ResultVector("frequency", VectorKind.Frequency, new FakeBackend.Storage(f)),
        [
            Density("V(onoise)", f => 5e-9 * Filter(f)),
            Density("V(inoise)", _ => 5e-9),
            Density("V(r1)", f => 4e-9 * Filter(f)),
            Density("v(r1.fl)", f => 4e-9 * Filter(f)),
            Density("V(c1)", f => 3e-9 * Filter(f)),
        ], [new StepRange(0, 0, f.Length, new Dictionary<string, double>())], isComplex: false, isLogScale: true);
    }

    [Fact]
    public Task A_noise_run_shows_the_output_noise_the_totals_and_the_parts() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1900, Height = 1000 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend { Results = _ => Noise() }, FakeBackend.Installation));
        window.Show();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));

        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.NoiseType);
        var profile = window.Editor.Session.ActiveProfile!;
        Assert.Equal(new Noise("V(out)", "V1", AcSweepType.Decade, 100, new Frequency(10), new Frequency(100e3)), profile.Analysis);

        await window.Run.RunCommand.ExecuteAsync(null);
        var results = window.RunResults;
        var plot = results.SelectedPlot!;
        await plot.Loaded;
        await plot.Measured;
        window.Settle();

        Assert.Equal(["V(onoise)"], plot.Legend.Select(v => v.Name));
        Assert.True(plot.XLogarithmic);
        Assert.False(plot.CanShowSpectrum);
        Assert.Equal("V/√Hz", plot.YUnit);
        var row = Assert.Single(plot.NoiseRows);
        Assert.Equal("10Hz to 100kHz", row.Band);
        Assert.Equal("R1 64.0%   C1 36.0%", row.Shares.Replace('\u00A0', ' '));
        Assert.EndsWith("V RMS", row.Input, StringComparison.Ordinal);

        // V(r1) is what the part R1 adds: it has its name, lights it, and probing it plots it.
        Assert.Equal("V(R1)", plot.Find("V(r1)")!.DisplayName);
        Assert.Equal([r1.Id], results.ObjectsOf("V(r1)")!);
        Assert.Equal("V(R1.fl)", plot.Find("V(r1.fl)")!.DisplayName);
        Assert.Equal([r1.Id], results.ObjectsOf("V(r1.fl)")!);
        Assert.Null(results.Probe(r1.Id));
        Assert.True(plot.Find("V(r1)")!.IsPlotted);
        var label = window.Editor.Sheet!.Labels.Single();
        Assert.Contains("Probe a part", results.Probe(label.Id), StringComparison.Ordinal);

        await plot.Loaded;
        await plot.Measured;
        window.Settle();
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "noise");
    });
}
