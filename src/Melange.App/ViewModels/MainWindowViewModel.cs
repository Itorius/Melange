using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Services;
using Melange.Application;
using Melange.Application.Settings;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>The main window: which result is open, and opening another one.</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private const string AppName = "Melange";

    private readonly SimulatorRegistry _simulators;
    private readonly IFileDialogs _dialogs;
    private readonly SettingsService? _settings;

    /// <param name="simulators">The simulator backends that read results.</param>
    /// <param name="dialogs">File pickers.</param>
    /// <param name="settings">Where recent files are kept; none in tests that do not need them.</param>
    public MainWindowViewModel(SimulatorRegistry simulators, IFileDialogs dialogs, SettingsService? settings = null)
    {
        _simulators = simulators;
        _dialogs = dialogs;
        _settings = settings;
        RecentFiles = [.. settings?.Current.RecentFiles ?? []];
        if (settings is not null)
        {
            ErrorMessage = settings.LoadWarning;
            settings.SaveFailed += (_, message) => ErrorMessage = message;
        }
    }

    /// <summary>Recently opened results, most recent first.</summary>
    public ObservableCollection<string> RecentFiles { get; }

    public bool HasRecentFiles => RecentFiles.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(HasDataset))]
    public partial Dataset? Dataset { get; private set; }

    /// <summary>What went wrong with the last open; null when nothing did.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>One per analysis in the open result.</summary>
    public ObservableCollection<PlotViewModel> PlotViews { get; } = [];

    [ObservableProperty]
    public partial PlotViewModel? SelectedPlot { get; set; }

    public bool HasSeveralPlots => PlotViews.Count > 1;

    public string Title => Dataset is null ? AppName : $"{Path.GetFileName(Dataset.Path)} - {AppName}";

    public bool HasDataset => Dataset is not null;

    /// <summary>Whether the plot shows how long each frame took to draw.</summary>
    [ObservableProperty]
    public partial bool ShowFrameTime { get; set; }

    /// <summary>Raised to ask the results view to fit the plot to its traces.</summary>
    public event EventHandler? ZoomToFitRequested;

    public void RequestZoomToFit() => ZoomToFitRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await _dialogs.PickResultFileAsync().ConfigureAwait(true);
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
            PlotViews.Clear();
            var pyramids = new PyramidCache();
            foreach (var plot in dataset.Plots)
            {
                PlotViews.Add(new PlotViewModel(plot, pyramids));
            }

            OnPropertyChanged(nameof(HasSeveralPlots));
            SelectedPlot = PlotViews.FirstOrDefault();
            SelectedPlot?.PlotDefault();

            ErrorMessage = null;
            UpdateRecentFiles(s => s.AddRecentFile(path));
        }
        catch (Exception e) when (e is RawFormatException or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = $"Could not open {Path.GetFileName(path)}: {e.Message}";
            if (e is FileNotFoundException or DirectoryNotFoundException)
            {
                UpdateRecentFiles(s => s.RemoveRecentFile(path));
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task OpenRecentAsync(string path) => OpenAsync(path);

    [RelayCommand]
    private void DismissError() => ErrorMessage = null;

    private void UpdateRecentFiles(Action<UserSettings> change)
    {
        if (_settings is null)
        {
            return;
        }

        _settings.Update(change);
        RecentFiles.Clear();
        foreach (var file in _settings.Current.RecentFiles)
        {
            RecentFiles.Add(file);
        }

        OnPropertyChanged(nameof(HasRecentFiles));
    }

    public void Dispose()
    {
        SelectedPlot = null;
        PlotViews.Clear();
        Dataset?.Dispose();
        Dataset = null;
    }

    private Dataset Open(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The file does not exist.", path);
        }

        return ResultsService.Open(path, _simulators)
            ?? throw new RawFormatException("No installed simulator backend recognises this file.");
    }
}
