using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Services;
using Melange.Application;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>One analysis in the opened result, as listed in the window.</summary>
public sealed record PlotSummary(string Name, AnalysisKind Kind, int Points, int Vectors, int Steps)
{
    public string Description =>
        $"{Kind}: {Vectors} vectors, {Points:N0} points" + (Steps > 1 ? $", {Steps} steps" : "");
}

/// <summary>The main window: which result is open, and opening another one.</summary>
public sealed partial class MainWindowViewModel(SimulatorRegistry simulators, IFileDialogs dialogs) : ObservableObject, IDisposable
{
    private const string AppName = "Melange";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(HasDataset))]
    public partial Dataset? Dataset { get; private set; }

    /// <summary>What went wrong with the last open; null when nothing did.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public ObservableCollection<PlotSummary> Plots { get; } = [];

    public string Title => Dataset is null ? AppName : $"{Path.GetFileName(Dataset.Path)} - {AppName}";

    public bool HasDataset => Dataset is not null;

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await dialogs.PickResultFileAsync().ConfigureAwait(true);
        if (path is not null)
        {
            await OpenAsync(path).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Opens a result file, replacing the current one. Failures are reported through
    /// <see cref="ErrorMessage"/>; the current result stays open then.
    /// </summary>
    public async Task OpenAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        IsBusy = true;
        try
        {
            // Only the header is read, but the file may sit on a slow drive.
            var dataset = await Task.Run(() => Open(path)).ConfigureAwait(true);
            Dataset?.Dispose();
            Dataset = dataset;
            Plots.Clear();
            foreach (var plot in dataset.Plots)
            {
                Plots.Add(new PlotSummary(plot.Name, plot.Kind, plot.PointCount, plot.Vectors.Count, plot.Steps.Count));
            }

            ErrorMessage = null;
        }
        catch (Exception e) when (e is RawFormatException or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Could not open {Path.GetFileName(path)}: {e.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void DismissError() => ErrorMessage = null;

    public void Dispose()
    {
        Dataset?.Dispose();
        Dataset = null;
    }

    private Dataset Open(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The file does not exist.", path);
        }

        return ResultsService.Open(path, simulators)
            ?? throw new RawFormatException("No installed simulator backend recognises this file.");
    }
}
