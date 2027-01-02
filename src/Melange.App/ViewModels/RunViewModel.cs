using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.Application;
using Melange.Application.Models;
using Melange.Application.Notifications;
using Melange.Application.Optimization;
using Melange.Core.Diagnostics;
using Melange.Library.VerilogA;
using Melange.Simulation;

namespace Melange.App.ViewModels;

/// <summary>A run that ended. A handler that keeps the results (the results view) sets <see cref="KeepsDataset"/>.</summary>
public sealed class RunFinishedEventArgs(string profile, RunResult result) : EventArgs
{
    public string Profile { get; } = profile;

    public RunResult Result { get; } = result;

    /// <summary>Set by the handler that takes the dataset and disposes it later; otherwise it is closed after the event.</summary>
    public bool KeepsDataset { get; set; }
}

/// <summary>What a run that goes on has got to.</summary>
public sealed record RunLiveEventArgs(string Profile, SimulationEvent.LiveData Data);

/// <summary>A simulator to run, and where it is installed; no installation when it was not found.</summary>
public sealed record SimulatorChoice(ISimulatorBackend Backend, SimulatorInstallation? Installation);

/// <summary>
/// Run and Cancel for the editor (M4): runs the picked profile of what is on screen, shows the run in the status bar
/// and says how it ended in a notification. One run at a time.
/// </summary>
public sealed partial class RunViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;
    private readonly Func<CancellationToken, Task<SimulatorChoice>> _locate;
    private readonly TimeProvider _time;
    private readonly DispatcherTimer _clock;
    private bool _starting;
    private string? _liveProfile;
    private SimulationEvent.LiveData? _latest;

    /// <param name="editor">The document whose picked profile runs.</param>
    /// <param name="runs">Runs one simulation at a time.</param>
    /// <param name="locate">Finds the simulator to run, each time Run is used (settings may have changed).</param>
    /// <param name="time">The clock for the elapsed time.</param>
    public RunViewModel(SchematicEditorViewModel editor, RunController runs, Func<CancellationToken, Task<SimulatorChoice>> locate, TimeProvider? time = null)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        Runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _locate = locate ?? throw new ArgumentNullException(nameof(locate));
        _time = time ?? TimeProvider.System;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _clock.Tick += (_, _) => OnPropertyChanged(nameof(Status));
        runs.StateChanged += (_, _) => Dispatcher.UIThread.Post(Update);
        runs.EventRaised += (_, e) =>
        {
            // On the simulator's thread. When the UI is busy, only the newest results wait for it.
            if (e is SimulationEvent.LiveData data && Interlocked.Exchange(ref _latest, data) is null)
            {
                Dispatcher.UIThread.Post(TellLive);
            }
        };
    }

    private void TellLive()
    {
        if (Interlocked.Exchange(ref _latest, null) is { } data && _liveProfile is { } profile)
        {
            RunLive?.Invoke(this, new RunLiveEventArgs(profile, data));
        }
    }

    public RunController Runs { get; }

    /// <summary>Where errors and outcomes are told; the window's, set when it has one.</summary>
    public NotificationCenter? Notifications { get; set; }

    /// <summary>Saves an untitled project (Save As), since runs are kept in the project folder; false when not saved.</summary>
    public Func<Task<bool>>? SaveProject { get; set; }

    /// <summary>Raised on the UI thread just before a run begins, with what runs on what ("Transient on LTspice").</summary>
    public event EventHandler<string>? RunStarted;

    /// <summary>Whether and how to show results while a run goes on, asked at the start of each; the window's settings.</summary>
    public Func<SimulationRunOptions>? LiveOptions { get; set; }

    /// <summary>Asks the user on the UI thread whether models that came with the project may run as native code. Never asked for a run of an agent's.</summary>
    public Func<IReadOnlyList<VerilogAModel>, Task<bool>>? AgreeToModels { get; set; }

    /// <summary>Raised on the UI thread a few times a second during a run, with its results so far.</summary>
    public event EventHandler<RunLiveEventArgs>? RunLive;

    /// <summary>Raised on the UI thread after every run that began, also when it could not be completed; after <see cref="RunFinished"/>.</summary>
    public event EventHandler? RunEnded;

    /// <summary>Raised on the UI thread when a run ends; its results are closed afterwards unless a handler keeps them.</summary>
    public event EventHandler<RunFinishedEventArgs>? RunFinished;

    /// <summary>How the last run of the open project went, for the status bar, such as "Transient finished in 0.4 s on LTspice".</summary>
    [ObservableProperty]
    public partial string LastRunText { get; private set; } = NoRunText;

    private const string NoRunText = "Not run yet";

    /// <summary>Forgets the last run: another project was opened.</summary>
    public void ForgetLastRun() => LastRunText = NoRunText;

    /// <summary>The last run, for tests; null before the first.</summary>
    public Task? LastRun { get; private set; }

    public bool IsRunning => Runs.IsRunning || _starting;

    /// <summary>The run in one line for the status bar, such as "Running Transient on LTspice · 3.2 s · 45 %".</summary>
    public string Status => Runs.Current is { } run ? Describe(run, _time.GetUtcNow()) : _starting ? "Starting…" : "";

    /// <summary>How far along the run is, 0 to 100; 0 when the simulator does not say.</summary>
    public double Percent => Runs.Current?.Fraction is { } f ? Math.Clamp(f, 0, 1) * 100 : 0;

    /// <summary>Whether the simulator does not say how far along it is.</summary>
    public bool IsIndeterminate => Runs.Current?.Fraction is null;

    public static string Describe(RunProgress run, DateTimeOffset now)
    {
        var elapsed = (now - run.Started).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
        var text = run.IsCancelling
            ? $"Cancelling {run.Profile}… · {elapsed} s"
            : $"{(run.Simulations is null ? "Running" : "Optimizing")} {run.Profile} on {run.Simulator} · {elapsed} s";
        if (!run.IsCancelling && run.Simulations is { } simulations and > 0)
        {
            text += $" · {simulations} {(simulations == 1 ? "simulation" : "simulations")}";
        }

        if (!run.IsCancelling && run.Fraction is { } fraction)
        {
            text += $" · {Math.Round(Math.Clamp(fraction, 0, 1) * 100):0} %";
        }

        return text;
    }

    private bool CanRun() => !IsRunning;

    /// <summary>Runs the picked profile; does nothing while a run is going on.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private Task RunAsync()
    {
        if (IsRunning)
        {
            return Task.CompletedTask;
        }

        LastRun = RunCoreAsync();
        return LastRun;
    }

    private async Task RunCoreAsync()
    {
        var session = _editor.Session;
        if (session.ActiveProfile is not { } profile)
        {
            Notifications?.Post(
                NotificationSeverity.Warning,
                "Nothing to run",
                "Add a simulation profile in the Simulation pane first.",
                new NotificationAction("Show Simulation", AppCommands.ShowSimulation));
            return;
        }

        SetStarting(true);
        try
        {
            if (await PrepareAsync(session).ConfigureAwait(true) is not var (backend, installation))
            {
                return;
            }

            await SimulateAsync(profile.Name, backend, installation, null, canAsk: true).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notifications?.Error($"{profile.Name} could not run", e.Message);
        }
        finally
        {
            EndRun();
        }
    }

    /// <summary>
    /// Runs a profile for an AI agent, as if the user had picked it and pressed Run: the results show in the window. Throws
    /// <see cref="InvalidOperationException"/> when a run is going on.
    /// </summary>
    internal async Task<RunResult> RunForAgentAsync(string profile, ISimulatorBackend backend, SimulatorInstallation installation, TimeSpan? timeout)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("A simulation is running already. Wait for it with get_run_status, or stop it with cancel_run.");
        }

        SetStarting(true);
        try
        {
            _editor.Session.SetActiveProfile(profile);
            var run = SimulateAsync(profile, backend, installation, timeout, canAsk: false);
            LastRun = run;
            return await run.ConfigureAwait(true);
        }
        finally
        {
            EndRun();
        }
    }

    /// <summary>Puts the question of a run, which works on another thread, to the user.</summary>
    private Func<IReadOnlyList<VerilogAModel>, CancellationToken, ValueTask<bool>>? AskAboutModels() =>
        AgreeToModels is { } ask ? async (models, _) => await Dispatcher.UIThread.InvokeAsync(() => ask(models)).ConfigureAwait(false) : null;

    /// <summary>Asks whether the code of the project, whose files it gets, may run.</summary>
    public Func<IReadOnlyList<string>, Task<bool>>? AgreeToCode { get; set; }

    private Func<IReadOnlyList<string>, CancellationToken, ValueTask<bool>>? AskAboutCode() =>
        AgreeToCode is { } ask ? async (files, _) => await Dispatcher.UIThread.InvokeAsync(() => ask(files)).ConfigureAwait(false) : null;

    private void EndRun()
    {
        SetStarting(false);
        Update();
        RunEnded?.Invoke(this, EventArgs.Empty);
    }

    private async Task<RunResult> SimulateAsync(string profile, ISimulatorBackend backend, SimulatorInstallation installation, TimeSpan? timeout, bool canAsk)
    {
        // The session may have been replaced by Save As; the run takes its snapshot now, before the first await.
        RunStarted?.Invoke(this, $"{profile} on {backend.DisplayName}");
        _liveProfile = profile;
        var run = Runs.RunAsync(_editor.Session, profile, backend, installation, (LiveOptions?.Invoke() ?? new SimulationRunOptions { LiveResults = true }) with { Timeout = timeout, AgreeToModels = canAsk ? AskAboutModels() : null, AgreeToCode = canAsk ? AskAboutCode() : null });
        SetStarting(false);
        RunResult result;
        try
        {
            result = await run.ConfigureAwait(true);
        }
        finally
        {
            _liveProfile = null;
        }

        Tell(profile, backend.DisplayName, result);
        var finished = new RunFinishedEventArgs(profile, result);
        try
        {
            RunFinished?.Invoke(this, finished);
        }
        finally
        {
            if (!finished.KeepsDataset)
            {
                result.Dataset?.Dispose();
            }
        }

        return result;
    }

    /// <summary>
    /// Finds values that reach the goals of the picked profile, in the place of a run. Null when it did not start; a notification
    /// says why.
    /// </summary>
    /// <param name="progress">Told on the UI thread how far it is.</param>
    public async Task<(string Profile, OptimizationResult Result)?> OptimizeAsync(Action<OptimizationProgress> progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (IsRunning || _editor.Session.ActiveProfile is not { } profile)
        {
            return null;
        }

        SetStarting(true);
        try
        {
            if (await PrepareAsync(_editor.Session).ConfigureAwait(true) is not var (backend, installation))
            {
                return null;
            }

            var run = Runs.OptimizeAsync(_editor.Session, profile.Name, backend, installation, new SimulationRunOptions { AgreeToModels = AskAboutModels(), AgreeToCode = AskAboutCode() }, p => Dispatcher.UIThread.Post(() => progress(p)));
            SetStarting(false);
            var result = await run.ConfigureAwait(true);
            LastRunText = result.Status switch
            {
                OptimizationStatus.Reached => $"{profile.Name}: goals reached after {Count(result.Simulations)}",
                OptimizationStatus.Closest => $"{profile.Name}: closest values after {Count(result.Simulations)}",
                OptimizationStatus.Cancelled => $"Optimizing {profile.Name} stopped",
                _ => $"Optimizing {profile.Name} failed",
            };
            if (result.Status == OptimizationStatus.Failed)
            {
                TellError($"{profile.Name} could not be optimized", result.Diagnostics.FirstOrDefault()?.Message, result.Diagnostics);
            }

            return (profile.Name, result);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notifications?.Error($"{profile.Name} could not be optimized", e.Message);
            return null;
        }
        finally
        {
            SetStarting(false);
            Update();
        }

        static string Count(int simulations) => $"{simulations} {(simulations == 1 ? "simulation" : "simulations")}";
    }

    /// <summary>Saves an untitled project and finds the simulator; null, and says why, when a run cannot begin.</summary>
    private async Task<(ISimulatorBackend Backend, SimulatorInstallation Installation)?> PrepareAsync(DocumentSession session)
    {
        if (session.Path is null && !(SaveProject is { } save && await save().ConfigureAwait(true)))
        {
            return null;
        }

        var choice = await _locate(CancellationToken.None).ConfigureAwait(true);
        if (choice.Installation is null)
        {
            Notifications?.Post(
                NotificationSeverity.Error,
                $"{choice.Backend.DisplayName} was not found",
                $"Install {choice.Backend.DisplayName} from Settings, or set where it is.",
                new NotificationAction($"Set up {choice.Backend.DisplayName}", AppCommands.SimulatorSettings));
            return null;
        }

        return (choice.Backend, choice.Installation);
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Cancel() => Runs.Cancel();

    private void Tell(string profile, string simulator, RunResult result)
    {
        var outcome = result.Outcome;
        switch (outcome.Status)
        {
            case RunStatus.Succeeded:
                var warnings = result.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
                // Its results are on screen; the status bar is enough.
                LastRunText = $"{profile} finished in {outcome.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s on {simulator}{(warnings > 0 ? $", {warnings} warning{(warnings == 1 ? "" : "s")}" : "")}";
                break;
            case RunStatus.Cancelled:
                LastRunText = $"{profile} cancelled";
                Notifications?.Info(LastRunText);
                break;
            default:
                var error = result.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error)?.Message ?? outcome.Message;
                LastRunText = $"{profile} failed";
                TellError(LastRunText, error, result.Diagnostics);
                break;
        }
    }

    private void TellError(string title, string? message, IReadOnlyList<Diagnostic> diagnostics) =>
        Notifications?.Post(NotificationSeverity.Error, title, message,
            diagnostics.Any(d => d.Code == CodeBlocks.NoCompilerCode) ? new NotificationAction("Set up the C++ compiler", AppCommands.SimulatorSettings)
            : diagnostics.Any(d => d.Code == CodeBlocks.NoVerilatorCode) ? new NotificationAction("Set up Verilator", AppCommands.SimulatorSettings) : null);

    private void SetStarting(bool starting)
    {
        if (_starting != starting)
        {
            _starting = starting;
            Update();
        }
    }

    private void Update()
    {
        if (IsRunning)
        {
            _clock.Start();
        }
        else
        {
            _clock.Stop();
        }

        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(IsIndeterminate));
        RunCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }
}
