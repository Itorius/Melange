using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Schematic.Editing;
using Melange.Simulation;
using Melange.Simulators.Ngspice;

namespace Melange.App.Tests;

public sealed class RunTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static (MainWindow Window, NotificationCenter Notifications) Window(FakeBackend? backend, SimulatorInstallation? installation = null)
    {
        var window = new MainWindow { Width = 1200, Height = 760 };
        var notifications = new NotificationCenter();
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: notifications);
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend ?? new FakeBackend(), backend is null ? null : installation ?? FakeBackend.Installation));
        window.Show();
        return (window, notifications);
    }

    private static Task Started(RunController runs)
    {
        var started = new TaskCompletionSource();
        runs.EventRaised += (_, e) =>
        {
            if (e is SimulationEvent.Started)
            {
                started.TrySetResult();
            }
        };
        return started.Task;
    }

    [Fact]
    public void The_status_says_what_runs_for_how_long_and_how_far()
    {
        var start = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var run = new RunProgress("Transient", "LTspice", start, null, null, false);

        Assert.Equal("Running Transient on LTspice · 1.5 s", RunViewModel.Describe(run, start.AddSeconds(1.5)));
        Assert.Equal("Running Transient on LTspice · 2.0 s · 45 %", RunViewModel.Describe(run with { Fraction = 0.45 }, start.AddSeconds(2)));
        Assert.Equal("Cancelling Transient… · 2.0 s", RunViewModel.Describe(run with { Fraction = 0.45, IsCancelling = true }, start.AddSeconds(2)));
    }

    [Fact]
    public Task Run_cancel_and_run_again() => Headless.RunAsync(async () =>
    {
        var backend = new FakeBackend { Hang = true };
        var (window, notifications) = Window(backend);
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        window.Settle();

        var started = Started(window.Run.Runs);
        Assert.True(window.Commands.Execute(AppCommands.Run));
        await started.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        window.Settle();

        Assert.True(window.Run.IsRunning);
        Assert.False(window.Run.RunCommand.CanExecute(null));
        Assert.False(window.FindControl<Button>("RunButton")!.IsEffectivelyEnabled);
        Assert.True(window.FindControl<StackPanel>("RunStatus")!.IsEffectivelyVisible);
        Assert.StartsWith("Running Transient on Fake", window.Run.Status, StringComparison.Ordinal);
        using (var frame = (Avalonia.Media.Imaging.WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "run-in-progress");
        }

        Assert.True(window.Commands.Execute(AppCommands.CancelRun));
        await window.Run.LastRun!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        window.Settle();
        Assert.False(window.Run.IsRunning);
        Assert.Equal("Transient cancelled", notifications.History[0].Title);
        Assert.False(window.FindControl<StackPanel>("RunStatus")!.IsVisible);

        backend.Hang = false;
        Assert.True(window.Commands.Execute(AppCommands.Run));
        await window.Run.LastRun!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        window.Settle();
        Assert.StartsWith("Transient finished in ", window.Named<TextBlock>("LastRunText").Text, StringComparison.Ordinal);
        Assert.Equal("Transient cancelled", notifications.History[0].Title);
        Assert.True(window.Run.RunCommand.CanExecute(null));
        Assert.Contains(RunHistory.List(window.Editor.Session.Folder!), r => r.Info.Status == RunStatus.Succeeded);
        window.Close();
    });

    /// <summary>With the installed ngspice, found as in the app.</summary>
    [Fact]
    [Trait("Requires", "ngspice")]
    public Task A_project_set_to_ngspice_runs_on_it() => Headless.RunAsync(async () =>
    {
        Assert.SkipWhen((await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken)).Count == 0, "ngspice is not installed.");
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window));
        window.Show();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        window.Simulation.SimulatorName = "ngspice";

        await window.Run.RunCommand.ExecuteAsync(null);
        window.Settle();

        var run = Assert.Single(RunHistory.List(_folder));
        Assert.Equal((RunStatus.Succeeded, "ngspice"), (run.Info.Status, run.Info.SimulatorId));
        Assert.NotNull(window.Results.Current);
        Assert.EndsWith(" s on ngspice", window.Run.LastRunText, StringComparison.Ordinal);
        await window.History.RefreshAsync();
        window.Settle();
        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "run-on-ngspice");
        window.Close();
    });

    [Fact]
    public Task An_untitled_project_is_saved_once_before_it_runs() => Headless.RunAsync(async () =>
    {
        var (window, notifications) = Window(new FakeBackend());
        var (rc, _) = RcProject.Create(Path.Combine(_folder, "source"));
        window.Editor.Apply(new AddObjects(window.Editor.Sheet!.Id, [.. rc.Schematic.Sheets[0].Objects.Values]));
        window.Editor.Session.Execute(new AddProfile(rc.Project.Profiles[0]));
        var asked = 0;
        window.Run.SaveProject = () =>
        {
            asked++;
            window.Editor.Session.Save(Path.Combine(_folder, "untitled", "untitled.mproj"));
            return Task.FromResult(true);
        };

        await window.Run.RunCommand.ExecuteAsync(null);
        await window.Run.RunCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.NotNull(window.Editor.Session.Path);
        Assert.DoesNotContain(notifications.History, n => n.Severity == NotificationSeverity.Error);
        window.Close();
    });

    [Fact]
    public Task Without_LTspice_the_message_offers_the_settings() => Headless.RunAsync(async () =>
    {
        var (window, notifications) = Window(backend: null);
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));

        await window.Run.RunCommand.ExecuteAsync(null);

        var error = notifications.History[0];
        Assert.Equal(NotificationSeverity.Error, error.Severity);
        Assert.Equal("Fake was not found", error.Title);
        Assert.Equal(AppCommands.SimulatorSettings, error.Action?.CommandId);

        window.Settle();
        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Set up Fake");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Settle();
        Assert.True(window.SettingsPage.IsOpen);
        Assert.DoesNotContain(error, notifications.Toasts);
        window.Close();
    });

    [Fact]
    public Task Without_a_profile_the_message_points_at_the_Simulation_pane() => Headless.RunAsync(async () =>
    {
        var (window, notifications) = Window(new FakeBackend());

        await window.Run.RunCommand.ExecuteAsync(null);

        Assert.Equal("Nothing to run", notifications.History[0].Title);
        Assert.Equal(AppCommands.ShowSimulation, notifications.History[0].Action?.CommandId);
        window.Close();
    });
}
