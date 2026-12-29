using System.Net;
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
    /// <param name="settings">Where the choice to look at start is saved; none in tests that do not need it.</param>
    public UpdatesViewModel(IAppUpdater updater, SettingsService? settings = null)
    {
        _updater = updater ?? throw new ArgumentNullException(nameof(updater));
        _settings = settings;
        ChecksAtStart = settings?.Current.CheckForUpdates ?? true;
        if (updater.ReadyVersion is { } ready)
        {
            _newVersion = ready;
            Stage = UpdateStage.Ready;
        }
    }

    /// <summary>Raised when an update has been downloaded.</summary>
    public event EventHandler? UpdateReady;

    /// <summary>Raised when GitHub refused the token at start: without a word, updates would just stop coming.</summary>
    public event EventHandler? TokenRefused;

    /// <summary>Closes Melange and installs the update, given by the window, which first asks about unsaved changes.</summary>
    public Func<Task>? Restart { get; set; }

    public string VersionText => $"Melange {_updater.CurrentVersion}";

    /// <summary>The version found; null for none.</summary>
    public string? NewVersion => _newVersion;

    public bool CanUpdate => _updater.CanUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsDownloading), nameof(IsReady))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(RestartCommand), nameof(RemoveTokenCommand))]
    public partial UpdateStage Stage { get; private set; }

    /// <summary>How much of the update is downloaded, in percent.</summary>
    [ObservableProperty]
    public partial int Progress { get; private set; }

    /// <summary>Look for updates at start.</summary>
    [ObservableProperty]
    public partial bool ChecksAtStart { get; set; }

    /// <summary>The token being typed or pasted. A saved one is never shown.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveTokenCommand))]
    public partial string TypedToken { get; set; } = string.Empty;

    public bool HasToken => _updater.Token is not null;

    /// <summary>Whether a token can be entered: one is needed, and none is saved.</summary>
    public bool AsksForToken => CanUpdate && _updater.NeedsToken;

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
            _ when _updater.NeedsToken => "Melange's repository is private. Updates need a GitHub token that can read it.",
            _ => "Not checked for updates yet.",
        };

    partial void OnChecksAtStartChanged(bool value)
    {
        if (_settings is not null && _settings.Current.CheckForUpdates != value)
        {
            _settings.Update(s => s.CheckForUpdates = value);
        }
    }

    /// <summary>Looks for an update if the settings say so. Being offline is no news: a failure shows only in the settings.</summary>
    public async Task CheckAtStartAsync()
    {
        if (ChecksAtStart && !await CheckForUpdateAsync().ConfigureAwait(true))
        {
            TokenRefused?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool CanSaveToken => !string.IsNullOrWhiteSpace(TypedToken);

    /// <summary>Keeps the typed token, encrypted, and tries it.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveToken))]
    private Task SaveTokenAsync()
    {
        SetToken(TypedToken.Trim());
        TypedToken = string.Empty;
        return CheckForUpdateAsync();
    }

    private bool CanRemoveToken => HasToken && Stage is not (UpdateStage.Checking or UpdateStage.Downloading);

    /// <summary>Forgets the token, as to enter a new one.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveToken))]
    private void RemoveToken() => SetToken(null);

    private void SetToken(string? token)
    {
        _updater.Token = token;
        _settings?.Update(s => s.UpdateToken = token is null ? null : SecretProtection.Protect(token));
        if (Stage != UpdateStage.Ready)
        {
            Stage = UpdateStage.Unknown;
        }

        OnPropertyChanged(nameof(HasToken));
        OnPropertyChanged(nameof(AsksForToken));
        OnPropertyChanged(nameof(StatusText));
        CheckCommand.NotifyCanExecuteChanged();
        RemoveTokenCommand.NotifyCanExecuteChanged();
    }

    private bool CanCheck => CanUpdate && !_updater.NeedsToken && Stage is not (UpdateStage.Checking or UpdateStage.Downloading or UpdateStage.Ready);

    /// <summary>Looks for a newer version, and downloads it.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckAsync() => CheckForUpdateAsync();

    /// <summary>False when GitHub refused the token; every other outcome is in <see cref="Stage"/>.</summary>
    private async Task<bool> CheckForUpdateAsync()
    {
        if (!CanCheck)
        {
            return true;
        }

        Stage = UpdateStage.Checking;
        try
        {
            _newVersion = await _updater.CheckAsync().ConfigureAwait(true);
            if (_newVersion is null)
            {
                Stage = UpdateStage.UpToDate;
                return true;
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
            // GitHub answers "not found" for a private repository that the token may not read.
            var refused = HasToken && e is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound };
            _error = refused
                ? "GitHub did not accept the token. It may have expired, or it may not read Melange's repository. Remove it and enter a new one."
                : e.Message;
            Stage = UpdateStage.Failed;
            return !refused;
        }

        Stage = UpdateStage.Ready;
        UpdateReady?.Invoke(this, EventArgs.Empty);
        return true;
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    private Task RestartAsync() => Restart?.Invoke() ?? Task.CompletedTask;

    /// <summary>Has the update installed once Melange has closed, which starts again with <paramref name="arguments"/>.</summary>
    public void InstallAfterExit(params IReadOnlyList<string> arguments) => _updater.InstallAfterExit(arguments);
}
