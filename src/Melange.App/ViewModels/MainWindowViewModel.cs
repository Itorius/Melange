using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Services;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Application.Settings;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>The main window: opening projects and results, recent files and notifications.</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private const string AppName = "Melange";

    private readonly SimulatorRegistry _simulators;
    private readonly IFileDialogs _dialogs;
    private readonly SettingsService? _settings;
    private readonly ExampleProjects? _examples;
    private Notification? _openError;

    /// <param name="simulators">The simulator backends that read results.</param>
    /// <param name="dialogs">File pickers.</param>
    /// <param name="settings">Where recent files are kept; none in tests that do not need them.</param>
    /// <param name="notifications">Where errors and warnings go; a new one when not given.</param>
    /// <param name="examples">The examples that come with Melange; none in tests that do not need them.</param>
    public MainWindowViewModel(SimulatorRegistry simulators, IFileDialogs dialogs, SettingsService? settings = null, NotificationCenter? notifications = null, ExampleProjects? examples = null)
    {
        _simulators = simulators;
        _dialogs = dialogs;
        _settings = settings;
        _examples = examples;
        Examples = examples?.Available ?? [];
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
        : ResultsText ?? "Ready";

    /// <summary>What the results view shows, for the status bar; null for nothing. Set by the window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? ResultsText { get; set; }

    /// <summary>File pickers.</summary>
    public IFileDialogs Dialogs => _dialogs;

    /// <summary>
    /// Opens a project file (<c>.mproj</c>), given by the window; returns why it failed, or null when it opened.
    /// Without one, project files are opened as results.
    /// </summary>
    public Func<string, Task<string?>>? ProjectOpener { get; set; }

    /// <summary>Imports an LTspice schematic as a new project, given by the window; answers as <see cref="ProjectOpener"/> does.</summary>
    public Func<string, Task<string?>>? Importer { get; set; }

    /// <summary>Shows an opened result file and closes it when it is done with it, given by the window.</summary>
    public Action<Dataset>? ResultsOpener { get; set; }

    /// <summary>The result file shown while no project is open, for the window title; null for none. Set by the window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string? ResultTitle { get; set; }

    /// <summary>The open project's title, for the window title.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string? ProjectTitle { get; set; }

    /// <summary>Recently opened projects and results, most recent first.</summary>
    public ObservableCollection<string> RecentFiles { get; }

    public bool HasRecentFiles => RecentFiles.Count > 0;

    /// <summary>The examples that come with Melange.</summary>
    public IReadOnlyList<Example> Examples { get; }

    public bool HasExamples => Examples.Count > 0;

    /// <summary>What went wrong with the last open; null when nothing did.</summary>
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsBusy { get; private set; }

    public string Title => ResultTitle is not null ? $"{ResultTitle} - {AppName}"
        : ProjectTitle is not null ? $"{ProjectTitle} - {AppName}"
        : AppName;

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
    /// Opens a project (through <see cref="ProjectOpener"/>), an LTspice schematic (through <see cref="Importer"/>) or a result file (through <see cref="ResultsOpener"/>). Failures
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
            if (ResultsOpener is { } show)
            {
                show(dataset);
            }
            else
            {
                dataset.Dispose();
            }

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

    /// <summary>Told the folder of an example that was just copied for the user. What is in it came with Melange.</summary>
    public Action<string>? ExampleCopied { get; set; }

    /// <summary>Opens the user's copy of an example project, made the first time, or imports an LTspice one.</summary>
    [RelayCommand]
    private async Task OpenExampleAsync(Example example)
    {
        if (_examples is not { } examples)
        {
            return;
        }

        string file;
        bool copied;
        try
        {
            (file, copied) = await Task.Run(() => examples.Prepare(example)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowError($"Could not open the example {example.Title}: {e.Message}");
            return;
        }

        await OpenAsync(file).ConfigureAwait(true);
        if (copied)
        {
            ExampleCopied?.Invoke(Path.GetDirectoryName(file)!);
            Notifications.Info($"{example.Title} is now in your documents", $"Your changes and runs stay in {Path.GetDirectoryName(file)}. Delete that folder to start over with the original.");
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
