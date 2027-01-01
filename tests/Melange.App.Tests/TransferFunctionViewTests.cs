using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Melange.Analysis;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Results;

namespace Melange.App.Tests;

public sealed class TransferFunctionViewTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static Plot Result(params double[] resistances)
    {
        var stepped = resistances.Length > 1;
        ResultVector Vector(string name, string unit, Func<double, double> value) => new(name, VectorKind.Other, new FakeBackend.Storage([.. resistances.Select(value)]), unit);
        return new Plot("Transfer Function", AnalysisKind.TransferFunction, stepped ? Vector("R", "", r => r) : null,
            [Vector("gain", "", r => 3e3 / (3e3 + r)), Vector("Rin", "Ω", r => 3e3 + r), Vector("Rout", "Ω", r => r < 4e3 ? 3e3 * r / (3e3 + r) : 1e20)],
            [.. resistances.Select((r, i) => new StepRange(i, i, 1, stepped ? new Dictionary<string, double> { ["R"] = r } : []))], isComplex: false);
    }

    [Fact]
    public Task A_transfer_function_is_a_table_and_a_sweep_has_a_row_per_step() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1900, Height = 1000 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        double[] resistances = [1e3];
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend { Results = _ => Result(resistances) }, FakeBackend.Installation));
        window.Show();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));

        window.Simulation.AddProfileCommand.Execute(AnalysisFormViewModel.TransferFunctionType);
        Assert.Equal(new TransferFunction("V(out)", "V1"), window.Editor.Session.ActiveProfile!.Analysis);
        Assert.Equal("Transfer function from V1 to V(out)", window.Simulation.Summary);
        Assert.False(window.Simulation.CanMeasure);

        await window.Run.RunCommand.ExecuteAsync(null);
        window.Settle();
        var single = window.Results.SelectedPlot!;
        Assert.Equal([new("Gain", "750m"), new("Input resistance", "4kΩ"), new("Output resistance", "750Ω")], single.Rows);
        Assert.Empty(single.TransferRows);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "transfer-function");
        }

        resistances = [1e3, 3e3, 5e3];
        await window.Run.RunCommand.ExecuteAsync(null);
        var plot = window.Results.SelectedPlot!;
        await plot.Loaded;
        window.Settle();
        Assert.Equal(["gain"], plot.Legend.Select(v => v.Name));
        Assert.Equal([new("R=1k", "750m", "4kΩ", "750Ω"), new("R=3k", "500m", "6kΩ", "1.5kΩ"), new("R=5k", "375m", "8kΩ", "infinite")], plot.TransferRows);
        Assert.Contains("two resistances", window.Results.Probe(r1.Id), StringComparison.Ordinal);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "transfer-function-steps");
        }
    });
}
