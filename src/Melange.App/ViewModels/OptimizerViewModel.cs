using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Application.Optimization;
using Melange.Schematic;

namespace Melange.App.ViewModels;

/// <summary>
/// Starts the optimizer for the picked profile and shows what it found. The schematic changes only when the values are applied,
/// as one undo step.
/// </summary>
public sealed partial class OptimizerViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;
    private readonly RunViewModel _run;
    private OptimizationResult? _result;
    private string? _profile;
    private object? _session;
    private bool _working;

    public OptimizerViewModel(SchematicEditorViewModel editor, RunViewModel run)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _run = run ?? throw new ArgumentNullException(nameof(run));
        run.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RunViewModel.IsRunning))
            {
                OptimizeCommand.NotifyCanExecuteChanged();
            }
        };
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SchematicEditorViewModel.Sheet) or nameof(SchematicEditorViewModel.Session) or nameof(SchematicEditorViewModel.CanUndo))
            {
                Update();
            }
        };
    }

    public ObservableCollection<OptimizedValue> Values { get; } = [];

    public ObservableCollection<OptimizedGoal> Goals { get; } = [];

    /// <summary>Why it could not start.</summary>
    public ObservableCollection<string> Errors { get; } = [];

    /// <summary>Whether the optimizer is working, from the click until its result is there.</summary>
    [ObservableProperty]
    public partial bool IsWorking { get; private set; }

    /// <summary>How far it is, such as "48 simulations, 1 of 2 goals reached".</summary>
    [ObservableProperty]
    public partial string Progress { get; private set; } = "";

    /// <summary>Whether there is a result of the picked profile to show.</summary>
    [ObservableProperty]
    public partial bool HasResult { get; private set; }

    public bool HasValues => Values.Count > 0;

    public bool IsReached => _result?.Status == OptimizationStatus.Reached;

    /// <summary>How it ended, in one line.</summary>
    public string Title => _result switch
    {
        null => "",
        { Status: OptimizationStatus.Reached, Edit: null } => "The present values reach every goal",
        { Status: OptimizationStatus.Reached } => _result.Goals.Count == 1 ? "Goal reached" : "All goals reached",
        { Status: OptimizationStatus.Failed } => "Could not optimize",
        { Status: OptimizationStatus.Cancelled } => _result.Edit is null ? "Stopped before it found better values" : "Stopped; the best values so far",
        { Edit: null } => "No better values found",
        _ => "Not every goal can be reached; the closest values",
    };

    /// <summary>What was needed to find it, such as "48 simulations".</summary>
    public string Effort => _result is { Status: not OptimizationStatus.Failed } r ? Count(r.Simulations) : "";

    /// <summary>What to do with the values: they can be applied, or they are in the schematic already.</summary>
    public string ApplyText => CanApply() || _result?.Edit is null ? "Apply values" : "Applied";

    public bool HasEdit => _result?.Edit is not null;

    /// <summary>The last optimization, for tests; null before the first.</summary>
    public Task? Last { get; private set; }

    private bool CanOptimize() => !_working && !_run.IsRunning && _editor.Session.ActiveProfile?.Optimization is { Variables.IsEmpty: false, Goals.IsEmpty: false };

    /// <summary>Looks for values that reach the goals.</summary>
    [RelayCommand(CanExecute = nameof(CanOptimize))]
    private Task OptimizeAsync() => Last = OptimizeCoreAsync();

    private async Task OptimizeCoreAsync()
    {
        SetWorking(true);
        Show(null, null);
        Progress = "Starting…";
        try
        {
            if (await _run.OptimizeAsync(p => Progress = $"{Count(p.Simulations)}, {p.GoalsMet} of {p.Goals} {(p.Goals == 1 ? "goal" : "goals")} reached").ConfigureAwait(true) is var (profile, result))
            {
                Show(profile, result);
            }
        }
        finally
        {
            SetWorking(false);
        }
    }

    /// <summary>Stops it; the best values until then are shown.</summary>
    [RelayCommand]
    private void Stop() => _run.CancelCommand.Execute(null);

    private bool CanApply()
    {
        if (_result?.Edit is not { } edit)
        {
            return false;
        }

        try
        {
            var schematic = _editor.Session.Schematic;
            return !edit.Apply(schematic).Equals(schematic);
        }
        catch (EditException)
        {
            return false; // a part or parameter is no longer there
        }
    }

    /// <summary>Gives the schematic the values found.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        if (_result?.Edit is { } edit)
        {
            _editor.Session.Execute(edit);
            Update();
        }
    }

    private static string Count(int simulations) => $"{simulations} {(simulations == 1 ? "simulation" : "simulations")}";

    private void SetWorking(bool working)
    {
        _working = IsWorking = working;
        OptimizeCommand.NotifyCanExecuteChanged();
    }

    private void Show(string? profile, OptimizationResult? result)
    {
        _profile = profile;
        _session = _editor.Session;
        _result = result;
        Values.Clear();
        Goals.Clear();
        Errors.Clear();
        foreach (var value in result?.Values ?? [])
        {
            Values.Add(value);
        }

        foreach (var goal in result?.Goals ?? [])
        {
            Goals.Add(goal);
        }

        foreach (var error in result?.Diagnostics ?? [])
        {
            Errors.Add(error.Message);
        }

        OnPropertyChanged(nameof(HasValues));
        OnPropertyChanged(nameof(IsReached));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Effort));
        OnPropertyChanged(nameof(HasEdit));
        Update();
    }

    /// <summary>Another profile may be picked, or the schematic have changed.</summary>
    private void Update()
    {
        HasResult = _result is not null && ReferenceEquals(_session, _editor.Session) && string.Equals(_profile, _editor.Session.ActiveProfile?.Name, StringComparison.Ordinal);
        OnPropertyChanged(nameof(ApplyText));
        ApplyCommand.NotifyCanExecuteChanged();
        OptimizeCommand.NotifyCanExecuteChanged();
    }
}
