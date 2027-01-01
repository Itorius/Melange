using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Analysis;
using Melange.App.Services;
using Melange.Application;
using Melange.Core.Units;
using Melange.Schematic;
using Melange.Simulators.LTspice;

namespace Melange.App.ViewModels;

/// <summary>
/// The Simulation pane (M4): the project's profiles, and a form for the picked one with its analysis, sweeps,
/// measurements and optimizer. The picked profile is the one Run runs, also chosen in the toolbar. Every change goes through the
/// document session as an undo step; typing into one profile merges into one step.
/// </summary>
public sealed partial class SimulationPaneViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;
    private SimulationProfile? _shown;
    private readonly SchematicSignals _signals;
    private bool _loading;
    private string? _active;

    public SimulationPaneViewModel(SchematicEditorViewModel editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _signals = new SchematicSignals(editor);
        editor.PropertyChanged += (_, e) =>
        {
            // The editor refreshes on every session change, on the UI thread; Sheet is set on each.
            if (e.PropertyName == nameof(SchematicEditorViewModel.Simulator))
            {
                OnPropertyChanged(nameof(SimulatorName));
                OnPropertyChanged(nameof(CanCompress));
            }

            if (e.PropertyName is nameof(SchematicEditorViewModel.Sheet) or nameof(SchematicEditorViewModel.Session) or nameof(SchematicEditorViewModel.CanUndo))
            {
                Refresh();
            }
        };
        Refresh();
    }

    private DocumentSession Session => _editor.Session;

    /// <summary>The profiles' names, in order.</summary>
    public ObservableCollection<string> Profiles { get; } = [];

    /// <summary>The picked profile's name: the one shown and the one Run runs.</summary>
    public string? ActiveProfile
    {
        get => _active;
        set
        {
            if (value is null || string.Equals(_active, value, StringComparison.Ordinal) || _loading)
            {
                return;
            }

            try
            {
                Session.SetActiveProfile(value);
                Error = null;
            }
            catch (EditException e)
            {
                Error = e.Message;
            }

            Refresh();
        }
    }

    /// <summary>The simulators to pick from.</summary>
    public static IReadOnlyList<string> SimulatorNames { get; } = [.. KnownSimulators.All.Select(s => s.DisplayName)];

    /// <summary>The simulator the project runs on. Picking it is not an undo step.</summary>
    public string SimulatorName
    {
        get => _editor.Simulator.DisplayName;
        set
        {
            if (KnownSimulators.All.FirstOrDefault(s => s.DisplayName == value) is { } picked && picked.Id != _editor.Simulator.Id)
            {
                Session.SetSimulator(picked.Id);
            }
        }
    }

    /// <summary>Whether to ask if waveforms may be compressed: only LTspice does that.</summary>
    public bool CanCompress => _editor.Simulator.Id == LTspiceBackend.SimulatorId;

    public bool HasProfile => _shown is not null;

    public bool HasNoProfile => _shown is null;

    /// <summary>The picked profile's name, as typed; committing renames it.</summary>
    public FieldViewModel? Name { get; private set; }

    /// <summary>Whether LTspice may compress waveforms (lossy); off keeps results exact.</summary>
    public FieldViewModel? Compress { get; private set; }

    public static IReadOnlyList<string> AnalysisTypes => AnalysisFormViewModel.Types;

    public AnalysisFormViewModel? Analysis { get; private set; }

    public ObservableCollection<SweepFormViewModel> Sweeps { get; } = [];

    public ObservableCollection<MeasurementFormViewModel> Measurements { get; } = [];

    /// <summary>The tolerance runs (Monte Carlo, worst case).</summary>
    public ToleranceFormViewModel? Tolerance { get; private set; }

    /// <summary>The values the optimizer may change.</summary>
    public ObservableCollection<OptimizationVariableFormViewModel> Variables { get; } = [];

    /// <summary>What the optimizer has to reach.</summary>
    public ObservableCollection<OptimizationGoalFormViewModel> Goals { get; } = [];

    /// <summary>The most simulations the optimizer may use.</summary>
    public FieldViewModel? MaxSimulations { get; private set; }

    /// <summary>Runs the optimizer; set by the window, which has the simulator.</summary>
    [ObservableProperty]
    public partial OptimizerViewModel? Optimizer { get; set; }

    /// <summary>Whether the profile has sweeps or tolerances, which the optimizer leaves out.</summary>
    public bool LeavesOutRepeats => _shown is { Sweeps.IsEmpty: false } or { Tolerance: not null };

    /// <summary>What keeps the optimizer from starting; ordinary runs do not mind.</summary>
    public ObservableCollection<string> OptimizationProblems { get; } = [];

    public bool CanAddSweep => Sweeps.Count < SimulationProfile.MaxSweeps;

    /// <summary>What a new measurement or goal is about.</summary>
    private string DefaultSignal => _shown?.Analysis is SParameters ? "S21" : "V(out)";

    /// <summary>Whether the picked profile has results to take measurements from; a transfer function has values already.</summary>
    public bool CanMeasure => _shown?.Analysis is not TransferFunction;

    /// <summary>Problems with the picked profile as a whole, such as two measurements with one name.</summary>
    public ObservableCollection<string> Problems { get; } = [];

    /// <summary>The last change that could not be made; null when the last one worked.</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>Adds a profile of the given analysis type (a transient one by default) and picks it.</summary>
    [RelayCommand]
    private void AddProfile(string? type)
    {
        SimulationAnalysis analysis = type switch
        {
            AnalysisFormViewModel.AcType => new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(1e6)),
            AnalysisFormViewModel.NoiseType => new Noise("V(out)", FirstSource() ?? "V1", AcSweepType.Decade, 100, new Frequency(10), new Frequency(100e3)),
            AnalysisFormViewModel.DcType => new DcSweep(FirstSource() ?? "V1", 0, 5, 0.1),
            AnalysisFormViewModel.TransferFunctionType => new TransferFunction("V(out)", FirstSource() ?? "V1"),
            AnalysisFormViewModel.SParametersType => new SParameters(AcSweepType.Decade, 100, new Frequency(1e6), new Frequency(1e9)),
            AnalysisFormViewModel.OperatingPointType => new OperatingPoint(),
            _ => new Tran(new Time(10e-3)),
        };
        var baseName = DirectiveToProfile.DefaultName(analysis);
        var name = baseName;
        for (var n = 2; Session.FindProfile(name) is not null; n++)
        {
            name = $"{baseName} {n}";
        }

        if (Execute(new AddProfile(new SimulationProfile(name, analysis))))
        {
            ActiveProfile = name;
        }
    }

    /// <summary>Renames a profile; <see cref="Error"/> says why when it cannot have that name.</summary>
    public void RenameProfile(string name, string newName)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(newName);
        if (Session.FindProfile(name) is { } profile && !string.Equals(profile.Name, newName, StringComparison.Ordinal))
        {
            Execute(new UpdateProfile(profile.Name, profile with { Name = newName }));
        }
    }

    [RelayCommand]
    private void DuplicateProfile()
    {
        if (_shown is null)
        {
            return;
        }

        var name = Melange.Application.DuplicateProfile.FreeName(new ProjectState(Session.Schematic, Session.Project.Profiles), _shown.Name);
        if (Execute(new DuplicateProfile(_shown.Name, name)))
        {
            ActiveProfile = name;
        }
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (_shown is not null)
        {
            Execute(new RemoveProfile(_shown.Name));
        }
    }

    [RelayCommand]
    private void AddSweep()
    {
        if (_shown is not null && CanAddSweep)
        {
            Commit(_shown with { Sweeps = _shown.Sweeps.Add(SweepFormViewModel.Default) }, merge: false);
        }
    }

    [RelayCommand]
    private void RemoveSweep(SweepFormViewModel sweep)
    {
        var index = Sweeps.IndexOf(sweep);
        if (_shown is not null && index >= 0)
        {
            Commit(_shown with { Sweeps = _shown.Sweeps.RemoveAt(index) }, merge: false);
        }
    }

    [RelayCommand]
    private void AddMeasurement()
    {
        if (_shown is null)
        {
            return;
        }

        var name = "m1";
        for (var n = 2; _shown.Measurements.Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            name = $"m{n}";
        }

        Measurement measurement = _shown.Analysis switch
        {
            OperatingPoint => new ValueAtMeasurement(name, "V(out)"),
            Noise => new RangeMeasurement(name, RangeStatistic.Integral, "V(onoise)"),
            SParameters => new RangeMeasurement(name, RangeStatistic.Max, DefaultSignal),
            _ => MeasurementFormViewModel.Default(name),
        };
        Commit(_shown with { Measurements = _shown.Measurements.Add(measurement) }, merge: false);
    }

    [RelayCommand]
    private void RemoveMeasurement(MeasurementFormViewModel measurement)
    {
        var index = Measurements.IndexOf(measurement);
        if (_shown is not null && index >= 0)
        {
            Commit(_shown with { Measurements = _shown.Measurements.RemoveAt(index) }, merge: false);
        }
    }

    [RelayCommand]
    private void AddVariable()
    {
        if (_shown is not null)
        {
            var settings = _shown.Optimization ?? new OptimizationSettings();
            var name = _signals.Names(SignalUse.Adjustable).FirstOrDefault(n => IsPassive(n) && !settings.Variables.Any(v => string.Equals(v.Name, n, StringComparison.OrdinalIgnoreCase))) ?? "R1";
            CommitOptimization(settings with { Variables = settings.Variables.Add(new OptimizationVariable(name)) });
        }

        // A source or a load is seldom what should change.
        static bool IsPassive(string name) => name[(name.LastIndexOf(':') + 1)..].ToUpperInvariant()[0] is 'R' or 'C' or 'L';
    }

    [RelayCommand]
    private void RemoveVariable(OptimizationVariableFormViewModel variable)
    {
        var index = Variables.IndexOf(variable);
        if (_shown?.Optimization is { } settings && index >= 0)
        {
            CommitOptimization(settings with { Variables = settings.Variables.RemoveAt(index) });
        }
    }

    [RelayCommand]
    private void AddGoal()
    {
        if (_shown is not null)
        {
            var settings = _shown.Optimization ?? new OptimizationSettings();
            CommitOptimization(settings with { Goals = settings.Goals.Add(OptimizationGoalFormViewModel.Default(_shown)) });
        }
    }

    [RelayCommand]
    private void RemoveGoal(OptimizationGoalFormViewModel goal)
    {
        var index = Goals.IndexOf(goal);
        if (_shown?.Optimization is { } settings && index >= 0)
        {
            CommitOptimization(settings with { Goals = settings.Goals.RemoveAt(index) });
        }
    }

    private void CommitOptimization(OptimizationSettings settings) =>
        Commit(_shown! with { Optimization = settings.IsEmpty ? null : settings }, merge: false);

    /// <summary>Builds the profile from the forms and applies it, when every field reads.</summary>
    private void FormChanged()
    {
        if (_loading || _shown is null || Name is null || Compress is null || Analysis is null || Tolerance is null)
        {
            return;
        }

        var analysis = Analysis.Build();
        var sweeps = Sweeps.Select(s => s.Build()).ToList();
        var measurements = Measurements.Select(m => m.Build()).ToList();
        var variables = Variables.Select(v => v.Build()).ToList();
        var goals = Goals.Select(g => g.Build()).ToList();
        if (Name.HasError || analysis is null || sweeps.Any(s => s is null) || measurements.Any(m => m is null) || !Tolerance.IsValid
            || MaxSimulations is not { HasError: false } || variables.Any(v => v is null) || goals.Any(g => g is null))
        {
            return;
        }

        var profile = _shown with
        {
            Name = Name.Text.Trim(),
            Analysis = analysis,
            Sweeps = [.. sweeps!],
            Measurements = [.. measurements!],
            Tolerance = Tolerance.Build(),
            CompressWaveforms = Compress.IsChecked,
            Optimization = variables.Count + goals.Count == 0 ? null : new OptimizationSettings { Variables = [.. variables!], Goals = [.. goals!], MaxSimulations = (int)MaxSimulations.Number!.Value },
        };
        Commit(profile, merge: string.Equals(profile.Name, _shown.Name, StringComparison.Ordinal));
    }

    private void Commit(SimulationProfile profile, bool merge)
    {
        if (_shown is not null && !Equals(profile, _shown))
        {
            // Shown before it is applied, so the refresh the change causes keeps the forms (and the keyboard) as they are.
            var name = _shown.Name;
            _shown = profile;
            UpdateSummary();
            Execute(new UpdateProfile(name, profile), merge);
        }
    }

    private bool Execute(ProjectEdit edit, bool merge = false)
    {
        try
        {
            Session.Execute(edit, merge);
            Error = null;
            return true;
        }
        catch (EditException e)
        {
            Error = e.Message;
            Refresh(force: true);
            return false;
        }
    }

    private string? FirstSource() =>
        Session.Schematic.Sheets.SelectMany(s => s.Components).Select(c => c.Designator)
            .FirstOrDefault(d => d.StartsWith('V') || d.StartsWith('I'));

    private void Refresh() => Refresh(force: false);

    /// <summary>Shows the session's profiles; the forms are rebuilt only when the picked profile changed elsewhere (undo, another pane).</summary>
    private void Refresh(bool force)
    {
        _loading = true;
        try
        {
            var names = Session.Project.Profiles.Select(p => p.Name).ToList();
            if (!Profiles.SequenceEqual(names))
            {
                Profiles.Clear();
                foreach (var name in names)
                {
                    Profiles.Add(name);
                }
            }

            var active = Session.ActiveProfile;
            if (!string.Equals(_active, active?.Name, StringComparison.Ordinal))
            {
                _active = active?.Name;
                OnPropertyChanged(nameof(ActiveProfile));
            }

            if (!force && Equals(active, _shown) && (active is null || FormsMatch(active)) && (active is null) == (Analysis is null))
            {
                _shown = active;
                UpdateProblems();
                return;
            }

            Show(active);
        }
        finally
        {
            _loading = false;
        }
    }

    private bool FormsMatch(SimulationProfile profile) =>
        Sweeps.Count == profile.Sweeps.Length && Measurements.Count == profile.Measurements.Length
        && Variables.Count == (profile.Optimization?.Variables.Length ?? 0) && Goals.Count == (profile.Optimization?.Goals.Length ?? 0);

    private void Show(SimulationProfile? profile)
    {
        _shown = profile;
        Sweeps.Clear();
        Measurements.Clear();
        Variables.Clear();
        Goals.Clear();
        if (profile is null)
        {
            Name = Compress = MaxSimulations = null;
            Analysis = null;
            Tolerance = null;
        }
        else
        {
            Name = new FieldViewModel("name", "Name", FieldKind.Title, profile.Name);
            Name.OnChanged(FormChanged);
            Compress = new FieldViewModel("compress", "Let LTspice compress waveforms (smaller, less exact)", FieldKind.Toggle, profile.CompressWaveforms ? "true" : "false");
            Compress.OnChanged(FormChanged);
            Analysis = new AnalysisFormViewModel(profile.Analysis) { Signals = _signals };
            Analysis.OnChanged(FormChanged);
            Tolerance = new ToleranceFormViewModel(profile.Tolerance);
            Tolerance.OnChanged(FormChanged);
            foreach (var sweep in profile.Sweeps)
            {
                var form = new SweepFormViewModel(sweep) { Signals = _signals };
                form.OnChanged(FormChanged);
                Sweeps.Add(form);
            }

            foreach (var measurement in profile.Measurements)
            {
                var form = new MeasurementFormViewModel(measurement, DefaultSignal) { Signals = _signals };
                form.OnChanged(FormChanged);
                Measurements.Add(form);
            }

            var optimization = profile.Optimization ?? new OptimizationSettings();
            MaxSimulations = new FieldViewModel("maxSimulations", "Simulations at most", FieldKind.Integer, optimization.MaxSimulations.ToString(CultureInfo.InvariantCulture), hint: "It stops sooner when every goal is reached");
            MaxSimulations.OnChanged(FormChanged);
            foreach (var variable in optimization.Variables)
            {
                var form = new OptimizationVariableFormViewModel(variable) { Signals = _signals };
                form.OnChanged(FormChanged);
                Variables.Add(form);
            }

            foreach (var goal in optimization.Goals)
            {
                var form = new OptimizationGoalFormViewModel(goal, DefaultSignal) { Signals = _signals };
                form.OnChanged(FormChanged);
                Goals.Add(form);
            }
        }

        UpdateProblems();
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Compress));
        OnPropertyChanged(nameof(Analysis));
        OnPropertyChanged(nameof(Tolerance));
        OnPropertyChanged(nameof(MaxSimulations));
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(HasNoProfile));
        OnPropertyChanged(nameof(CanAddSweep));
    }

    /// <summary>What Run will do, in one line, such as "Transient, 10 ms, 5 values of R1 = 5 runs".</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    /// <summary>The tab with the sweeps and tolerances, with how many there are.</summary>
    [ObservableProperty]
    public partial string RepeatTitle { get; private set; } = "Repeat";

    /// <summary>The tab with the measurements, with how many there are.</summary>
    [ObservableProperty]
    public partial string MeasureTitle { get; private set; } = "Measure";

    private void UpdateSummary()
    {
        var repeats = (_shown?.Sweeps.Length ?? 0) + (_shown?.Tolerance is null ? 0 : 1);
        var measurements = _shown?.Measurements.Length ?? 0;
        RepeatTitle = repeats == 0 ? "Repeat" : $"Repeat ({repeats})";
        MeasureTitle = measurements == 0 ? "Measure" : $"Measure ({measurements})";
        Summary = _shown is null ? "" : SummaryOf(_shown);
    }

    internal static string SummaryOf(SimulationProfile profile)
    {
        var parts = new List<string>
        {
            profile.Analysis switch
            {
                Tran t => $"Transient, {Show(t.Stop.Value, Unit.Second)}",
                Ac ac => $"AC, {Frequencies(ac.Sweep, ac.Start, ac.Stop, ac.Frequencies.Count())}",
                Noise n => $"Noise at {n.Output}, {Frequencies(n.Sweep, n.Start, n.Stop, n.Frequencies.Count())}",
                TransferFunction tf => $"Transfer function from {tf.Source} to {tf.Output}",
                SParameters sp => $"S-parameters, {Frequencies(sp.Sweep, sp.Start, sp.Stop, 0)}",
                DcSweep dc => $"DC sweep of {dc.Source}, {Show(dc.Start)} to {Show(dc.Stop)}",
                _ => "Operating point",
            },
        };
        long? runs = 1;
        foreach (var sweep in profile.Sweeps)
        {
            parts.Add(sweep.RunCount is { } n ? $"{n} {(n == 1 ? "value" : "values")} of {sweep.Target}" : $"values of {sweep.Target}");
            runs *= sweep.RunCount;
        }

        if (profile.Tolerance is { } tolerance)
        {
            // How many runs a worst case takes depends on the parts, so it is known only when it runs.
            parts.Add(tolerance.Mode == ToleranceMode.MonteCarlo ? $"{tolerance.Runs + 1} tolerance runs" : "worst case of the tolerances");
            runs = tolerance.Mode == ToleranceMode.MonteCarlo ? runs * (tolerance.Runs + 1) : null;
        }

        return string.Join(", ", parts) + (parts.Count > 1 && runs is { } total ? $" = {total} {(total == 1 ? "run" : "runs")}" : "");

        static string Show(double value, Unit? unit = null) => EngineeringNotation.FormatDisplay(value, unit);

        static string Frequencies(AcSweepType sweep, Frequency start, Frequency stop, int listed) =>
            sweep == AcSweepType.List ? $"{listed} {(listed == 1 ? "frequency" : "frequencies")}" : $"{Show(start.Value, Unit.Hertz)} to {Show(stop.Value, Unit.Hertz)}";
    }

    private void UpdateProblems()
    {
        UpdateSummary();
        Problems.Clear();
        foreach (var diagnostic in _shown?.Validate() ?? [])
        {
            Problems.Add(diagnostic.Message);
        }

        OptimizationProblems.Clear();
        if (_shown?.Optimization is { IsEmpty: false } optimization)
        {
            foreach (var diagnostic in optimization.Validate(_shown))
            {
                OptimizationProblems.Add(diagnostic.Message);
            }
        }

        OnPropertyChanged(nameof(CanAddSweep));
        OnPropertyChanged(nameof(CanMeasure));
        OnPropertyChanged(nameof(LeavesOutRepeats));
    }
}
