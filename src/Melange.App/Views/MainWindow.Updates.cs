using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.Application.Notifications;

namespace Melange.App.Views;

/// <summary>Updates of Melange itself: the commands, the notification, and the restart that installs one.</summary>
public sealed partial class MainWindow
{
    private RelayCommand? _restartToUpdate;

    /// <summary>Melange's version and updates; null until <see cref="UseUpdates"/>.</summary>
    public UpdatesViewModel? Updates { get; private set; }

    /// <summary>Whether Melange is open more than once. Tests replace it.</summary>
    public Func<bool> OtherCopiesRun { get; set; } = RunningCopies.Others;

    private void InitializeUpdateCommands()
    {
        Commands.Handle(AppCommands.CheckForUpdates, new RelayCommand(() =>
        {
            SettingsPage.Section = SettingsViewModel.UpdatesSection;
            SettingsPage.Open();
            Updates?.CheckCommand.Execute(null);
        }));
        _restartToUpdate = new RelayCommand(() => _ = RestartToUpdateAsync(), () => Updates?.IsReady == true);
        Commands.Handle(AppCommands.RestartToUpdate, _restartToUpdate);
    }

    /// <summary>Shows <paramref name="updates"/> in the settings, and looks for an update once the window is open.</summary>
    public void UseUpdates(UpdatesViewModel updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        Updates = SettingsPage.Updates = updates;
        updates.Restart = RestartToUpdateAsync;
        updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UpdatesViewModel.IsReady))
            {
                _restartToUpdate?.NotifyCanExecuteChanged();
            }
        };
        updates.UpdateReady += (_, _) => ViewModel?.Notifications.Post(
            NotificationSeverity.Info,
            $"Melange {updates.NewVersion} is ready",
            "Restart to use it now, or it is installed the next time you start Melange.",
            new NotificationAction("Restart now", AppCommands.RestartToUpdate));
        updates.TokenRefused += (_, _) => ViewModel?.Notifications.Post(
            NotificationSeverity.Warning,
            "Melange cannot look for updates",
            "GitHub did not accept the token. It may have expired.",
            new NotificationAction("Open settings", AppCommands.CheckForUpdates));
        _restartToUpdate?.NotifyCanExecuteChanged();
        Opened += (_, _) => _ = updates.CheckAtStartAsync();
    }

    /// <summary>Closes Melange, after asking about unsaved changes, and has the update installed and the project opened again.</summary>
    public async Task RestartToUpdateAsync()
    {
        if (Updates is not { IsReady: true } updates)
        {
            return;
        }

        // Its end would go unnoticed.
        if (SettingsPage.LTspiceSetup?.IsBusy == true)
        {
            ViewModel?.Notifications.Warning("LTspice is still being installed", "Finish or cancel that first, then restart to update Melange.");
            return;
        }

        // The updater ends every Melange, without asking about unsaved changes.
        if (OtherCopiesRun())
        {
            ViewModel?.Notifications.Warning("Close the other Melange windows first", "The update replaces the program they run.");
            return;
        }

        if (!await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            return;
        }

        updates.InstallAfterExit(Editor.Session.Path is { } path ? [path] : []);
        _closeConfirmed = true;
        Close();
    }
}
