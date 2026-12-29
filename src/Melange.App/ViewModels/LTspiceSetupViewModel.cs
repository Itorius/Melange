using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Simulation.Provisioning;
using Melange.Simulators.LTspice;

namespace Melange.App.ViewModels;

/// <summary>
/// Installing LTspice from the settings: shown while Melange does not find it. Downloads the vendor's installer, opens
/// it, and looks again when it is closed.
/// </summary>
public sealed partial class LTspiceSetupViewModel : ObservableObject
{
    private readonly Func<SimulatorDownload, IProgress<InstallProgress>, CancellationToken, Task<InstallResult>> _install;
    private CancellationTokenSource? _cancel;

    /// <param name="download">The installer for this computer; null when there is none to offer.</param>
    /// <param name="install">Downloads and opens it, as <see cref="SimulatorInstaller.InstallAsync"/> does.</param>
    public LTspiceSetupViewModel(
        SimulatorDownload? download,
        Func<SimulatorDownload, IProgress<InstallProgress>, CancellationToken, Task<InstallResult>> install)
    {
        _install = install ?? throw new ArgumentNullException(nameof(install));
        Download = download;
    }

    public SimulatorDownload? Download { get; }

    /// <summary>Raised on the UI thread after an installation from here, when LTspice is found.</summary>
    public event EventHandler? Installed;

    /// <summary>Looks for LTspice and sets <see cref="IsMissing"/>, given by the settings.</summary>
    public Func<Task>? Refresh { get; set; }

    /// <summary>Opens the vendor's page in the browser, given by the window.</summary>
    public Func<Uri, Task>? OpenPage { get; set; }

    /// <summary>Whether LTspice is known to be missing; false until <see cref="Refresh"/> has looked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOffered))]
    public partial bool IsMissing { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOffered))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>Whether the download can still be cancelled; the vendor's installer has its own Cancel.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    public partial bool CanCancel { get; private set; }

    /// <summary>What is going on, such as "Downloading LTspice · 12 of 60 MB".</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>How far the download is, 0 to 100.</summary>
    [ObservableProperty]
    public partial double Percent { get; private set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; private set; } = true;

    /// <summary>How the last try ended, when LTspice is still missing or Windows has to restart; null for nothing to tell.</summary>
    [ObservableProperty]
    public partial string? Outcome { get; private set; }

    /// <summary>Whether to show the offer to install, or the installation going on.</summary>
    public bool IsOffered => IsMissing || IsBusy;

    public bool HasDownload => Download is not null;

    public string InstallText => $"Install LTspice {Download?.Version}";

    public string Explanation => Download is { } d
        ? $"Melange can download LTspice {d.Version} ({InMegabytes(d.SizeInBytes)} MB) from {d.Url.Host} and open {d.Vendor}' installer. The installer asks you to accept its licence."
        : "Melange cannot install LTspice on this computer. Download it from Analog Devices, install it and come back.";

    private bool CanInstall() => !IsBusy && HasDownload;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (Download is not { } download)
        {
            return;
        }

        using var cancel = _cancel = new CancellationTokenSource();
        IsBusy = CanCancel = true;
        Outcome = null;
        Show(new InstallProgress(InstallStage.Downloading, 0, download.SizeInBytes));
        try
        {
            // Reports arrive in order on the UI thread; one that is late must not overwrite the end.
            var progress = new Progress<InstallProgress>(p =>
            {
                if (_cancel == cancel)
                {
                    Show(p);
                }
            });
            var result = await _install(download, progress, cancel.Token).ConfigureAwait(true);
            if (Refresh is { } refresh)
            {
                await refresh().ConfigureAwait(true);
            }

            Outcome = result.Status switch
            {
                InstallStatus.Failed => result.Message,
                InstallStatus.RestartNeeded => "Restart Windows to finish installing LTspice.",
                InstallStatus.Finished when IsMissing => "The installer was closed, and Melange still does not find LTspice. If you installed it in a folder of your own, set that folder here.",
                _ => null,
            };
            if (!IsMissing && result.Status is InstallStatus.Finished or InstallStatus.RestartNeeded)
            {
                Installed?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _cancel = null;
            IsBusy = CanCancel = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        CanCancel = false;
        _cancel?.Cancel();
    }

    [RelayCommand]
    private Task ShowPageAsync() => OpenPage?.Invoke(LTspiceDownloads.Page) ?? Task.CompletedTask;

    private static long InMegabytes(long bytes) => bytes / 1_000_000;

    private void Show(InstallProgress progress)
    {
        IsIndeterminate = progress.Stage != InstallStage.Downloading;
        Percent = progress.Total > 0 ? Math.Clamp(100.0 * progress.Received / progress.Total, 0, 100) : 0;
        Status = progress.Stage switch
        {
            InstallStage.Downloading => $"Downloading LTspice · {InMegabytes(progress.Received)} of {InMegabytes(progress.Total)} MB",
            InstallStage.Checking => "Checking the download…",
            _ => "Continue in the LTspice installer.",
        };
        if (progress.Stage == InstallStage.Installing)
        {
            CanCancel = false;
        }
    }
}
