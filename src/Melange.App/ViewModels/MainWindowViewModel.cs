using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Services;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Application.Settings;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>The main window: which result is open, and opening another one or a project.</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private const string AppName = "Melange";

    private readonly SimulatorRegistry _simulators;
    private readonly IFileDialogs _dialogs;
    private readonly SettingsService? _settings;
    private Notification? _openError;

    /// <param name="simulators">The simulator backends that read results.</param>
    /// <param name="dialogs">File pickers.</param>
    /// <param name="settings">Where recent files are kept; none in tests that do not need them.</param>
    /// <param name="notifications">Where errors and warnings go; a new one when not given.</param>
    public MainWindowViewModel(SimulatorRegistry simulators, IFileDialogs dialogs, SettingsService? settings = null, NotificationCenter? notifications = null)
    {
        _simulators = simulators;
        _dialogs = dialogs;
        _settings = settings;
        Notifications = notifications ?? new NotificationCenter();
        Notifications.UnreadCountChanged += (_, _) => OnPropertyChanged(nameof(UnreadNotifications));
        RecentFiles = [.. settings?.Current.RecentFiles ?? []];
        if (settings is not null)
        {
            if (settings.LoadWarning is { } warning)
            {
                ErrorMessage = warning;
                Notifications.Warning("Settings were reset", warning);
            }

            settings.SaveFailed += (_, message) =>
            {
                ErrorMessage = message;
                Notifications.Error("Settings not saved", message);
            };
        }
    }

    /// <summary>Errors, warnings and results to tell the user about.</summary>
    public NotificationCenter Notifications { get; }

    /// <summary>Notifications the user has not looked at in the list yet.</summary>
    public int UnreadNotifications => Notifications.UnreadCount;

    /// <summary>One line for the status bar: what is open, or what is going on.</summary>
    public string StatusText =>
        IsBusy ? "Opening…"
        : Dataset is null ? "Ready"
        : SelectedPlot is null ? Path.GetFileName(Dataset.Path)
        : $"{Path.GetFileName(Dataset.Path)} · {SelectedPlot.Name} · {Count(SelectedPlot.Plot.Vectors.Count, "vector")}";

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    /// <summary>File pickers.</summary>
    public IFileDialogs Dialogs => _dialogs;

    /// <summary>
    /// Opens a project file (<c>.mproj</c>), given by the window; returns why it failed, or null when it opened.
    /// Without one, project files are opened as results.
    /// </summary>
    public Func<string, Task<string?>>? ProjectOpener { get; set; }

    /// <summary>Imports an LTspice schematic as a new project, given by the window; answers as <see cref="ProjectOpener"/> does.</summary>
    public Func<string, Task<string?>>? Importer { get; set; }

    /// <summary>The open project's tab title, for the window title when no result is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string? ProjectTitle { get; set; }

    /// <summary>Recently opened projects and results, most recent first.</summary>
    public ObservableCollection<string> RecentFiles { get; }

    public bool HasRecentFiles => RecentFiles.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(HasDataset), nameof(StatusText))]
    public partial Dataset? Dataset { get; private set; }

    /// <summary>What went wrong with the last open; null when nothing did.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsBusy { get; private set; }

    /// <summary>One per analysis in the open result.</summary>
    public ObservableCollection<PlotViewModel> PlotViews { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(SelectedAnalysis))]
    public partial PlotViewModel? SelectedPlot { get; set; }

    /// <summary>The one of <see cref="PlotViews"/> that is shown, as itself or as its spectrum.</summary>
    public PlotViewModel? SelectedAnalysis
    {
        get => SelectedPlot?.Waveform;
        set
        {
            if (value is not null && !ReferenceEquals(value, SelectedAnalysis))
            {
                SelectedPlot = value;
            }
        }
    }

    partial void OnSelectedPlotChanged(PlotViewModel? oldValue, PlotViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.Replaced -= OnPlotReplaced;
        }

        if (newValue is not null)
        {
            newValue.Replaced += OnPlotReplaced;
        }
    }

    private void OnPlotReplaced(object? sender, PlotViewModel other) => SelectedPlot = other;

    public bool HasSeveralPlots => PlotViews.Count > 1;

    public string Title => Dataset is not null ? $"{Path.GetFileName(Dataset.Path)} - {AppName}"
        : ProjectTitle is not null ? $"{ProjectTitle} - {AppName}"
        : AppName;

    public bool HasDataset => Dataset is not null;

    /// <summary>Whether the plot shows how long each frame took to draw.</summary>
    [ObservableProperty]
    public partial bool ShowFrameTime { get; set; }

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
    /// Opens a project (through <see cref="ProjectOpener"/>), an LTspice schematic (through <see cref="Importer"/>) or a result file, replacing the current one. Failures
    /// are reported through <see cref="ErrorMessage"/>; what was open stays open then.
    /// </summary>
    public async Task OpenAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (ProjectOpener is not null && path.EndsWith(Melange.IO.ProjectStore.ProjectExtension, StringComparison.OrdinalIgnoreCase))
        {
            await OpenProjectAsync(path).ConfigureAwait(true);
            return;
        }

        if (Importer is not null && path.EndsWith(ProjectImport.LTspiceExtension, StringComparison.OrdinalIgnoreCase))
        {
            await ImportAsync(path).ConfigureAwait(true);
            return;
        }

        IsBusy = true;
        try
        {
            var dataset = await OpenDatasetAsync(path).ConfigureAwait(true);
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

            ShowError(null);
            UpdateRecentFiles(s => s.AddRecentFile(path));
        }
        catch (Exception e) when (e is RawFormatException or IOException or UnauthorizedAccessException)
        {
            ShowError($"Could not open {Path.GetFileName(path)}: {e.Message}");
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

    /// <summary>Asks for an LTspice schematic and imports it.</summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        if (Importer is not null && await _dialogs.PickImportFileAsync().ConfigureAwait(true) is { } path)
        {
            await ImportAsync(path).ConfigureAwait(true);
        }
    }

    // Not a recent file: opening it again would import it again, not open the project it became.
    private async Task ImportAsync(string path)
    {
        var error = await Importer!(path).ConfigureAwait(true);
        if (error is not "")
        {
            ShowError(error);
        }
    }

    private async Task OpenProjectAsync(string path)
    {
        var error = await ProjectOpener!(path).ConfigureAwait(true);
        if (error is null)
        {
            ShowError(null);
            UpdateRecentFiles(s => s.AddRecentFile(path));
        }
        else if (error.Length > 0)
        {
            ShowError(error);
            if (!File.Exists(path))
            {
                UpdateRecentFiles(s => s.RemoveRecentFile(path));
            }
        }
    }

    /// <summary>Records a project file the window saved, as the most recent file.</summary>
    public void AddRecentFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        UpdateRecentFiles(s => s.AddRecentFile(path));
    }

    /// <summary>
    /// Reports a failed open or save as an error notification, replacing the previous one; null withdraws it.
    /// A message of the form "title: detail" is shown as a title with the detail below it.
    /// </summary>
    public void ShowError(string? message)
    {
        ErrorMessage = message;
        if (_openError is not null)
        {
            Notifications.Withdraw(_openError);
            _openError = null;
        }

        if (message is null)
        {
            return;
        }

        var split = message.IndexOf(": ", StringComparison.Ordinal);
        _openError = split > 0 ? Notifications.Error(message[..split], message[(split + 2)..]) : Notifications.Error(message);
    }

    [RelayCommand]
    private Task OpenRecentAsync(string path) => OpenAsync(path);

    [RelayCommand]
    private void DismissError()
    {
        ErrorMessage = null;
        if (_openError is not null)
        {
            Notifications.Dismiss(_openError);
        }
    }

    [RelayCommand]
    private void DismissNotification(Notification notification) => Notifications.Dismiss(notification);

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

    /// <summary>Opens a result file without showing it; the caller closes it.</summary>
    /// <remarks>Only the header is read, but the file may sit on a slow drive.</remarks>
    public Task<Dataset> OpenDatasetAsync(string path) => Task.Run(() => Open(path));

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
