using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Services;

namespace Melange.App.ViewModels;

/// <summary>How far an update is.</summary>
public enum UpdateStage
{
    /// <summary>Not looked yet.</summary>
    Unknown,
    Checking,
    UpToDate,
    Downloading,

    /// <summary>Downloaded; a restart installs it.</summary>
    Ready,
    Failed,
}

/// <summary>
/// Melange's own version and updates: looks for a newer one at start or when asked, downloads it in the background,
/// and installs it at a restart the user chooses, or else when Melange next starts.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly IAppUpdater _updater;
    private readonly SettingsService? _settings;
    private string? _newVersion;
    private string? _error;

    /// <param name="updater">Finds and installs new versions.</param>
    /// <param name="settings">Where the choices to look at start and to get betas are saved; none in tests that do not need it.</param>
    public UpdatesViewModel(IAppUpdater updater, SettingsService? settings = null)
    {
        _updater = updater ?? throw new ArgumentNullException(nameof(updater));
        _settings = settings;
        ChecksAtStart = settings?.Current.CheckForUpdates ?? true;
        GetsBetas = settings?.Current.GetsBetas ?? false;
        if (updater.ReadyVersion is { } ready)
        {
            _newVersion = ready;
            Stage = UpdateStage.Ready;
        }
    }

    /// <summary>Raised when an update has been downloaded.</summary>
    public event EventHandler? UpdateReady;

    /// <summary>Closes Melange and installs the update, given by the window, which first asks about unsaved changes.</summary>
    public Func<Task>? Restart { get; set; }

    public string VersionText => $"Melange {_updater.CurrentVersion}";

    /// <summary>The version found; null for none.</summary>
    public string? NewVersion => _newVersion;

    public bool CanUpdate => _updater.CanUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsDownloading), nameof(IsReady), nameof(CanChooseBetas))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(RestartCommand))]
    public partial UpdateStage Stage { get; private set; }

    /// <summary>How much of the update is downloaded, in percent.</summary>
    [ObservableProperty]
    public partial int Progress { get; private set; }

    /// <summary>Look for updates at start.</summary>
    [ObservableProperty]
    public partial bool ChecksAtStart { get; set; }

    /// <summary>Update to beta versions too.</summary>
    [ObservableProperty]
    public partial bool GetsBetas { get; set; }

    /// <summary>Not while an update is looked for or downloaded, which goes by the earlier choice.</summary>
    public bool CanChooseBetas => Stage is not (UpdateStage.Checking or UpdateStage.Downloading);

    public bool IsDownloading => Stage == UpdateStage.Downloading;

    public bool IsReady => Stage == UpdateStage.Ready;

    public string StatusText => !CanUpdate
        ? "This copy was not installed with the Melange installer, so it does not update itself."
        : Stage switch
        {
            UpdateStage.Checking => "Looking for updates…",
            UpdateStage.UpToDate => "This is the newest version.",
            UpdateStage.Downloading => $"Downloading Melange {_newVersion}…",
            UpdateStage.Ready => $"Melange {_newVersion} is ready. It is installed when you restart Melange.",
            UpdateStage.Failed => $"Could not get updates: {_error}",
            _ => "Not checked for updates yet.",
        };

    partial void OnChecksAtStartChanged(bool value)
    {
        if (_settings is not null && _settings.Current.CheckForUpdates != value)
        {
            _settings.Update(s => s.CheckForUpdates = value);
        }
    }

    partial void OnGetsBetasChanged(bool value)
    {
        if (_settings is not null && _settings.Current.GetsBetas != value)
        {
            _settings.Update(s => s.GetsBetas = value);
        }

        // What the last check found no longer holds.
        if (Stage is UpdateStage.UpToDate or UpdateStage.Failed)
        {
            Stage = UpdateStage.Unknown;
        }
    }

    /// <summary>Looks for an update if the settings say so. Being offline is no news: a failure shows only in the settings.</summary>
    public async Task CheckAtStartAsync()
    {
        if (ChecksAtStart)
        {
            await CheckForUpdateAsync().ConfigureAwait(true);
        }
    }

    private bool CanCheck => CanUpdate && Stage is not (UpdateStage.Checking or UpdateStage.Downloading or UpdateStage.Ready);

    /// <summary>Looks for a newer version, and downloads it.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckAsync() => CheckForUpdateAsync();

    private async Task CheckForUpdateAsync()
    {
        if (!CanCheck)
        {
            return;
        }

        Stage = UpdateStage.Checking;
        try
        {
            _newVersion = await _updater.CheckAsync(GetsBetas).ConfigureAwait(true);
            if (_newVersion is null)
            {
                Stage = UpdateStage.UpToDate;
                return;
            }

            Progress = 0;
            Stage = UpdateStage.Downloading;
            // Progress<T> brings the reports to the UI thread.
            IProgress<int> progress = new Progress<int>(percent => Progress = percent);
            await _updater.DownloadAsync(progress.Report).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Whatever goes wrong with an update, Melange itself still works.
        catch (Exception e)
#pragma warning restore CA1031
        {
            _error = e.Message;
            Stage = UpdateStage.Failed;
            return;
        }

        Stage = UpdateStage.Ready;
        UpdateReady?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    private Task RestartAsync() => Restart?.Invoke() ?? Task.CompletedTask;

    /// <summary>Has the update installed once Melange has closed, which starts again with <paramref name="arguments"/>.</summary>
    public void InstallAfterExit(params IReadOnlyList<string> arguments) => _updater.InstallAfterExit(arguments);
}
