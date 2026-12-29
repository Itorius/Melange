using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Application.Settings;
using Melange.Simulation.Provisioning;
using Melange.Simulators.LTspice;

namespace Melange.App.Tests;

public sealed class UpdatesTests
{
    private sealed class FakeUpdater : IAppUpdater
    {
        public string? Newest { get; set; }

        public Exception? Error { get; set; }

        public int Checks { get; private set; }

        public IReadOnlyList<string>? InstalledWith { get; private set; }

        public string CurrentVersion => "0.1.0";

        public bool CanUpdate { get; init; } = true;

        public bool IsPrivate { get; init; }

        public bool NeedsToken => IsPrivate && Token is null;

        public string? Token { get; set; }

        public string? ReadyVersion { get; init; }

        public Task<string?> CheckAsync()
        {
            Checks++;
            return Error is null ? Task.FromResult(Newest) : Task.FromException<string?>(Error);
        }

        public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void InstallAfterExit(IReadOnlyList<string> arguments) => InstalledWith = arguments;
    }

    private static MainWindow Window(FakeUpdater updater)
    {
        var window = new MainWindow { OtherCopiesRun = () => false };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.UseUpdates(new UpdatesViewModel(updater));
        return window;
    }

    private static NotificationCenter Notifications(MainWindow window) => ((MainWindowViewModel)window.DataContext!).Notifications;

    [Fact]
    public async Task The_newest_version_says_so()
    {
        var updates = new UpdatesViewModel(new FakeUpdater());

        await updates.CheckCommand.ExecuteAsync(null);

        Assert.Equal("Melange 0.1.0", updates.VersionText);
        Assert.Equal(UpdateStage.UpToDate, updates.Stage);
        Assert.True(updates.CheckCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_failed_check_says_why_and_can_be_tried_again()
    {
        var updater = new FakeUpdater { Error = new HttpRequestException("No network.") };
        var updates = new UpdatesViewModel(updater);

        await updates.CheckAtStartAsync();
        Assert.Equal("Could not get updates: No network.", updates.StatusText);

        updater.Error = null;
        await updates.CheckCommand.ExecuteAsync(null);
        Assert.Equal(UpdateStage.UpToDate, updates.Stage);
    }

    [Fact]
    public async Task A_copy_that_was_not_installed_does_not_look_for_updates()
    {
        var updater = new FakeUpdater { CanUpdate = false, Newest = "0.2.0" };
        var updates = new UpdatesViewModel(updater);

        await updates.CheckAtStartAsync();

        Assert.Equal(0, updater.Checks);
        Assert.False(updates.CheckCommand.CanExecute(null));
        Assert.Contains("not installed with the Melange installer", updates.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Looking_at_start_can_be_turned_off_and_stays_off()
    {
        var path = Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json");
        var updates = new UpdatesViewModel(new FakeUpdater(), new SettingsService(new SettingsStore(path)));
        Assert.True(updates.ChecksAtStart);
        updates.ChecksAtStart = false;

        var updater = new FakeUpdater();
        var reloaded = new UpdatesViewModel(updater, new SettingsService(new SettingsStore(path)));
        await reloaded.CheckAtStartAsync();

        Assert.False(reloaded.ChecksAtStart);
        Assert.Equal(0, updater.Checks);
    }

    [Fact]
    public async Task A_private_repository_is_not_asked_without_a_token_and_a_saved_one_is_tried_at_once()
    {
        var updater = new FakeUpdater { IsPrivate = true };
        var settings = new SettingsService(new SettingsStore(Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json")));
        var updates = new UpdatesViewModel(updater, settings);

        await updates.CheckAtStartAsync();
        Assert.Equal(0, updater.Checks);
        Assert.True(updates.AsksForToken);
        Assert.False(updates.SaveTokenCommand.CanExecute(null));

        updates.TypedToken = " secret ";
        await updates.SaveTokenCommand.ExecuteAsync(null);

        Assert.Equal("secret", updater.Token);
        Assert.Equal("", updates.TypedToken);
        Assert.False(updates.AsksForToken);
        Assert.Equal(UpdateStage.UpToDate, updates.Stage);
        // Encrypted on Windows; elsewhere not kept at all.
        Assert.NotEqual("secret", settings.Current.UpdateToken);
        Assert.Equal(OperatingSystem.IsWindows() ? "secret" : null, SecretProtection.Unprotect(settings.Current.UpdateToken));

        updates.RemoveTokenCommand.Execute(null);
        Assert.Null(updater.Token);
        Assert.Null(settings.Current.UpdateToken);
        Assert.True(updates.AsksForToken);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.Unauthorized, 1)]
    [InlineData(System.Net.HttpStatusCode.NotFound, 1)]
    [InlineData(System.Net.HttpStatusCode.BadGateway, 0)]
    public Task A_refused_token_is_reported_at_start(System.Net.HttpStatusCode status, int reports) => Headless.RunAsync(() =>
    {
        var window = Window(new FakeUpdater { IsPrivate = true, Token = "old", Error = new HttpRequestException("No.", null, status) });
        window.Show();
        window.Settle();

        Assert.Equal(reports, Notifications(window).Toasts.Count(n => n.Title == "Melange cannot look for updates"));
        Assert.Equal(UpdateStage.Failed, window.Updates!.Stage);
        window.Close();
    });

    [Fact]
    public Task The_settings_ask_for_a_token() => Headless.RunAsync(() =>
    {
        var window = Window(new FakeUpdater { IsPrivate = true });
        window.Width = 1200;
        window.Height = 760;
        window.Show();
        Assert.True(window.Commands.Execute(AppCommands.CheckForUpdates));
        window.Settle();

        Assert.True(window.Named<TextBox>("UpdateToken").IsEffectivelyVisible);
        Assert.False(window.Named<Button>("RemoveUpdateToken").IsEffectivelyVisible);
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "settings-update-token");
        window.Close();
    });

    [Fact]
    public Task An_update_found_at_start_offers_a_restart_that_installs_it() => Headless.RunAsync(() =>
    {
        var updater = new FakeUpdater { Newest = "0.2.0" };
        var window = Window(updater);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        window.Settle();

        var notification = Assert.Single(Notifications(window).Toasts);
        Assert.Equal("Melange 0.2.0 is ready", notification.Title);
        Assert.Null(updater.InstalledWith);

        Assert.True(window.Commands.Execute(notification.Action!.CommandId));

        Assert.Empty(updater.InstalledWith!);
        Assert.True(closed);
    });

    [Fact]
    public Task Cancelling_the_unsaved_changes_question_keeps_Melange_open() => Headless.RunAsync(async () =>
    {
        var updater = new FakeUpdater { ReadyVersion = "0.2.0" };
        var window = Window(updater);
        window.ConfirmUnsaved = _ => Task.FromResult(UnsavedChoice.Cancel);
        window.Show();
        window.Editor.AddSheet();
        Assert.True(window.Editor.IsDirty);

        await window.RestartToUpdateAsync();

        Assert.Null(updater.InstalledWith);
        Assert.True(window.IsVisible);
        window.Close();
    });

    [Fact]
    public Task An_update_waits_for_the_other_open_copies() => Headless.RunAsync(async () =>
    {
        var updater = new FakeUpdater { ReadyVersion = "0.2.0" };
        var window = Window(updater);
        window.OtherCopiesRun = () => true;
        window.Show();

        await window.RestartToUpdateAsync();

        Assert.Null(updater.InstalledWith);
        Assert.Equal("Close the other Melange windows first", Assert.Single(Notifications(window).Toasts).Title);
        window.Close();
    });

    [Fact]
    public Task An_update_waits_for_the_LTspice_installer() => Headless.RunAsync(async () =>
    {
        var updater = new FakeUpdater { ReadyVersion = "0.2.0" };
        var window = Window(updater);
        var installer = new TaskCompletionSource<InstallResult>();
        var download = LTspiceDownloads.For(Melange.Simulation.HostOs.Windows, System.Runtime.InteropServices.Architecture.X64);
        var setup = new LTspiceSetupViewModel(download, (_, _, _) => installer.Task);
        window.UseSettings(new SettingsService(new SettingsStore(Path.Combine(Path.GetTempPath(), $"melange-{Guid.NewGuid():N}", "settings.json"))), setup);
        window.Show();
        var installing = setup.InstallCommand.ExecuteAsync(null);

        await window.RestartToUpdateAsync();
        Assert.Null(updater.InstalledWith);
        Assert.Equal("LTspice is still being installed", Assert.Single(Notifications(window).Toasts).Title);

        installer.SetResult(new InstallResult(InstallStatus.Finished));
        await installing;
        await window.RestartToUpdateAsync();
        Assert.NotNull(updater.InstalledWith);
    });

    [Fact]
    public Task The_settings_show_the_version_and_the_update() => Headless.RunAsync(() =>
    {
        var window = Window(new FakeUpdater { Newest = "0.2.0" });
        window.Width = 1200;
        window.Height = 760;
        window.Show();
        window.Settle();

        Assert.True(window.Commands.Execute(AppCommands.CheckForUpdates));
        window.Settle();

        Assert.True(window.SettingsPage.IsOpen);
        Assert.Equal("Melange 0.1.0", window.Named<TextBlock>("AppVersion").Text);
        Assert.Contains("0.2.0 is ready", window.Named<TextBlock>("UpdateStatus").Text, StringComparison.Ordinal);
        Assert.True(window.Named<Button>("RestartToUpdate").IsEffectivelyVisible);
        Assert.False(window.Named<Button>("CheckForUpdates").IsEffectivelyVisible);
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "settings-updates");
        window.Close();
    });
}
