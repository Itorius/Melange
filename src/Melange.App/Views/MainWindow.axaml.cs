using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Commands;
using Melange.Application.Commands;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Avalonia.Threading;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Shell;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Application.Models;
using Melange.Application.Notifications;
using Melange.IO;
using Melange.Netlist;
using Melange.Simulation;
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.VerilogA;

namespace Melange.App.Views;

public sealed partial class MainWindow : Window, ICommandHost
{
    public MainWindow()
        : this(AppCommands.CreateRegistry())
    {
    }

    public MainWindow(CommandRegistry registry)
        : this(registry, TitleBarLayout.Current)
    {
    }

    public MainWindow(CommandRegistry registry, TitleBarLayout titleBar)
    {
        ArgumentNullException.ThrowIfNull(titleBar);
        InitializeComponent();
        TitleBarLayout = titleBar;
        ConfirmUnsaved = AskUnsavedAsync;
        ConfirmRecover = AskRecoverAsync;
        ConfirmReplace = AskReplaceAsync;
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        Commands = new CommandRouter(registry);
        Editor = new SchematicEditorViewModel(Melange.Library.Sources.LibraryCatalog.CreateBasic());
        LibraryPane = new LibraryPaneViewModel(Editor);
        LibraryPane.Report = (isChanged, title, message) =>
        {
            if (isChanged)
            {
                ViewModel?.Notifications.Success(title, message);
            }
            else
            {
                ViewModel?.Notifications.Info(title, message);
            }
        };
        Inspector = new InspectorViewModel(Editor);
        WaveformOverlay.DataContext = Inspector.Waveform;
        ModelOverlay.DataContext = LibraryPane.Models;
        PartOverlay.DataContext = PartEditor = new PartEditorViewModel(Editor);
        Simulation = new SimulationPaneViewModel(Editor);
        TitleProfilePicker.DataContext = Simulation;
        TitleSimulatorPicker.DataContext = Simulation;
        FindSimulator = FindSimulatorAsync;
        _verilogA = VerilogAModels.ForUser(() => _settings?.Current.OpenVafExecutable);
        _code = CodeBlocks.ForUser(() => _settings?.Current.CppCompilerExecutable, _verilogA.Trust, () => _settings?.Current.VerilatorExecutable, () => _settings?.Current.GhdlExecutable);
        LibraryPane.KeepingModels = models => _verilogA.Trust.Add(models.Select(m => m.Hash));
        InitializePartEditor();
        LocateSimulator = token => FindSimulator(Editor.Simulator.Id, token);
        Run = new RunViewModel(Editor, new RunController(new SimulationService(new NetlistService(Editor.Library), null, _verilogA, _code)), ct => LocateSimulator(ct))
        {
            AgreeToModels = models => AskAboutModelsAsync(models, "Allow and run"),
            AgreeToCode = files => AskAboutCodeAsync(files, "Allow and run"),
            SaveProject = SaveProjectAsync,
        };
        Simulation.Optimizer = new OptimizerViewModel(Editor, Run);
        RunStatus.DataContext = StatusLog.DataContext = Run;
        History = new RunHistoryViewModel(Editor, Run)
        {
            OpenFile = OpenWithSystemAsync,
            RevealFolder = OpenWithSystemAsync,
            ConfirmDelete = async runs => await (runs is [var run]
                ? ChoiceDialog.AskAsync(this, "Melange", $"Delete the run of {run.Profile} from {run.Started}?", $"Its netlist, log and results ({run.Size}) are removed from the project folder.", "Delete", "Cancel")
                : ChoiceDialog.AskAsync(this, "Melange", $"Delete {(runs.Count == History!.Runs.Count ? "all " : "")}{runs.Count} runs?", $"Their netlists, logs and results ({RunHistoryViewModel.FormatSize(runs.Sum(r => r.Record.SizeInBytes))}) are removed from the project folder.", "Delete", "Cancel")).ConfigureAwait(true) == 0,
            ReportError = (title, message) => ViewModel?.Notifications.Error(title, message),
        };
        Log = new LogPaneViewModel(History, Run);
        Results = new ResultsViewModel(Editor, Run)
        {
            OpenResults = path => ViewModel?.OpenDatasetAsync(path) ?? throw new IOException("The window is closed."),
            NetlistNow = NetlistOf,
        };
        History.OpenRun = OpenRunAsync;
        Project = new ProjectPaneViewModel(Editor, Simulation, History, Results)
        {
            Execute = id => Commands.Execute(id),
            OpenFile = path => ViewModel?.OpenAsync(path) ?? Task.CompletedTask,
        };
        Project.ChangesRequested += (_, _) =>
        {
            Log.ShowingDiff = true;
            Workbench?.Show(WorkbenchIds.Log);
        };
        CursorsItem.DataContext = LogXItem.DataContext = NyquistItem.DataContext = SpectrumItem.DataContext = Results;
        Commands.Handle(AppCommands.Run, Run.RunCommand);
        Commands.Handle(AppCommands.CancelRun, Run.CancelCommand);
        StatusProblems.DataContext = Problems = new ProblemsViewModel(Editor);
        Editor.InspectRequested += (_, _) => FocusInspector();
        Editor.DefinitionsMoved += (_, moved) => ViewModel?.Notifications.Info("Not kept as text on the sheet", ProjectStore.Describe(moved));
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SchematicEditorViewModel.CanUndo) or nameof(SchematicEditorViewModel.CanRedo))
            {
                _undo?.NotifyCanExecuteChanged();
                _redo?.NotifyCanExecuteChanged();
            }
            else if (e.PropertyName == nameof(SchematicEditorViewModel.Tool) && Editor.Tool is not null)
            {
                // Placing from the Library pane: show the schematic and give it the keyboard.
                Workbench?.Show(WorkbenchIds.SchematicDocument);
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () => this.GetVisualDescendants().OfType<SchematicEditorView>().FirstOrDefault()?.SchematicCanvas.Focus(),
                    Avalonia.Threading.DispatcherPriority.Loaded);
            }
        };
        Commands.Handle(AppCommands.Open, new RelayCommand(() => ViewModel?.OpenCommand.Execute(null)));
        Commands.Handle(AppCommands.ImportLTspice, new RelayCommand(() => ViewModel?.ImportCommand.Execute(null)));
        Commands.Handle(AppCommands.NewPart, PartEditor.NewCommand);
        Commands.Handle(AppCommands.ImportModels, new RelayCommand(() => _ = PickModelsAsync()));
        Commands.Handle(AppCommands.ExportSchematic, new RelayCommand(() => _ = ExportSchematicAsync()));
        Commands.Handle(AppCommands.ExportLTspice, new RelayCommand(() => _ = ExportLTspiceAsync()));
        Commands.Handle(AppCommands.ExportPlot, new RelayCommand(() => _ = ExportPlotAsync()));
        Commands.Handle(AppCommands.ExportCsv, new RelayCommand(() => _ = ExportCsvAsync()));
        Commands.Handle(AppCommands.ExportTouchstone, new RelayCommand(() => _ = ExportTouchstoneAsync()));
        Commands.Handle(AppCommands.Exit, new RelayCommand(() => _ = RequestCloseAsync()));
        Commands.Handle(AppCommands.New, new RelayCommand(() => _ = NewProjectAsync()));
        Commands.Handle(AppCommands.Save, new RelayCommand(() => _ = SaveProjectAsync()));
        Commands.Handle(AppCommands.SaveAs, new RelayCommand(() => _ = SaveProjectAsAsync()));
        _zoomToFit = new RelayCommand(() => ActivePlotView?.AutoScale(), () => ActivePlot?.HasScale == true);
        Commands.Handle(AppCommands.ZoomToFit, _zoomToFit);
        Commands.Handle(AppCommands.FrameTime, new RelayCommand(() => ViewModel!.ShowFrameTime = !ViewModel.ShowFrameTime, () => ViewModel is not null));
        Commands.Handle(AppCommands.ToggleCursors, new RelayCommand(
            () => ActivePlot!.ShowCursors = !ActivePlot.ShowCursors,
            () => ActivePlot?.HasScale == true));
        Commands.Handle(AppCommands.ToggleLogX, new RelayCommand(
            () => ActivePlot!.XLogarithmic = !ActivePlot.XLogarithmic,
            () => ActivePlot is { CanUseLogX: true, ShowsNyquist: false }));
        Commands.Handle(AppCommands.ToggleBodePanes, new RelayCommand(
            () => ActivePlot!.StackedAxes = !ActivePlot.StackedAxes,
            () => ActivePlot?.ShowsBode == true));
        Commands.Handle(AppCommands.ToggleNyquist, new RelayCommand(
            () => ActivePlot!.IsNyquist = !ActivePlot.IsNyquist,
            () => ActivePlot?.HasPhase == true));
        _zoomToCriticalPoint = new RelayCommand(() => ActivePlotView?.ZoomToCriticalPoint(), () => ActivePlot is { HasPhase: true, Smith: null });
        Commands.Handle(AppCommands.ZoomToCriticalPoint, _zoomToCriticalPoint);
        Commands.Handle(AppCommands.ToggleSpectrum, new RelayCommand(
            () => ActivePlot!.IsSpectrum = !ActivePlot.IsSpectrum,
            () => ActivePlot?.CanShowSpectrum == true));
        Commands.Handle(AppCommands.ToggleEveryRun, new RelayCommand(
            () => ActivePlot!.ShowsEveryRun = !ActivePlot.ShowsEveryRun,
            () => ActivePlot?.CanShowBand == true));
        PaletteViewModel = new CommandPaletteViewModel(
            Commands,
            () => ViewModel?.RecentFiles ?? (IReadOnlyList<string>)[],
            path => ViewModel?.OpenRecentCommand.Execute(path),
            () => ViewModel?.Examples ?? [],
            example => ViewModel?.OpenExampleCommand.Execute(example));
        Palette.DataContext = PaletteViewModel;
        Commands.Handle(AppCommands.CommandPalette, new RelayCommand(PaletteViewModel.Open));
        SheetViewModel = new ShortcutSheetViewModel(Commands);
        Sheet.DataContext = SheetViewModel;
        Commands.Handle(AppCommands.ShortcutSheet, new RelayCommand(SheetViewModel.Open));
        SettingsOverlay.DataContext = SettingsPage = WatchScale(new SettingsViewModel(registry, locate: FindInstallationAsync));
        Workbench = new WorkbenchController(PaneContext);
        DockHost.Layout = Workbench.Layout;
        Workbench.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkbenchController.Layout))
            {
                DockHost.Layout = Workbench.Layout;
            }

            UpdateRail();
        };
        DataContextChanged += (_, _) =>
        {
            Workbench.RefreshContexts();
            if (ViewModel is { } viewModel)
            {
                viewModel.ProjectOpener = OpenProjectAsync;
                viewModel.ExampleCopied = _code.Trust;
                viewModel.Importer = ImportAsync;
                viewModel.ResultsOpener = Results.OpenFile;
                UpdateResultsText();
            }

            Run.Notifications = ViewModel?.Notifications;
        };
        History.RunsListed += (_, _) => Results.SetRuns([.. History.Runs.Select(r => r.Record)]);
        History.Deleting += (_, run) => Results.Release(run);
        History.CompareWith = run =>
        {
            if (Results.CompareWith(run) is { } why)
            {
                ViewModel?.Notifications.Post(NotificationSeverity.Info, "Nothing to compare", why);
            }
            else
            {
                Workbench.Show(WorkbenchIds.Results);
            }
        };
        History.CompareTogether = async runs =>
        {
            if (await Results.CompareTogetherAsync(runs).ConfigureAwait(true) is { } why)
            {
                ViewModel?.Notifications.Post(NotificationSeverity.Info, "Nothing to compare", why);
            }
            else
            {
                Workbench.Show(WorkbenchIds.Results);
            }
        };
        Results.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ResultsViewModel.SelectedPlot))
            {
                _zoomToFit.NotifyCanExecuteChanged();
                _zoomToCriticalPoint.NotifyCanExecuteChanged();
            }

            UpdateResultsText();
        };
        // The sheet gets the keyboard, so Esc cancels.
        Editor.PickingStarted += (_, _) => OnCanvas(_ => { });
        Results.ResultsOpened += (_, _) => Workbench.Show(WorkbenchIds.Results);
        Results.Probed += (_, _) => Workbench.Show(WorkbenchIds.Results);
        Results.LiveShown += (_, _) => Workbench.Show(WorkbenchIds.Results);
        // A run that works shows its results. One that fails shows why: its errors, on the parts they are about, or else its output.
        Run.RunStarted += (_, _) => Editor.RunDiagnostics = [];
        Run.RunFinished += (_, e) =>
        {
            Editor.RunDiagnostics = e.Result.Diagnostics;
            if (e.Result.Dataset is not null)
            {
                Workbench.Show(WorkbenchIds.Results);
            }

            if (e.Result.Diagnostics.Any(d => d.IsError))
            {
                Workbench.Show(WorkbenchIds.Problems);
            }
            else if (e.Result.Outcome.Status is not (Melange.Simulation.RunStatus.Succeeded or Melange.Simulation.RunStatus.Cancelled))
            {
                Workbench.Show(WorkbenchIds.Log);
            }
        };
        InitializeProjects();
        InitializeStartPage();
        foreach (var (command, pane) in PaneCommands)
        {
            // The rail and the status bar also close the pane they opened.
            Commands.Handle(command, new RelayCommand<string>(how =>
            {
                if (how == "toggle")
                {
                    Workbench.Toggle(pane);
                }
                else
                {
                    Workbench.Show(pane);
                }
            }));
        }

        Commands.Handle(AppCommands.MaximizeSchematic, new RelayCommand(() => Workbench.ToggleMaximized(WorkbenchIds.SchematicDocument)));
        Commands.Handle(AppCommands.MaximizeResults, new RelayCommand(() => Workbench.ToggleMaximized(WorkbenchIds.Results)));
        InitializeUpdateCommands();
        InitializeSchematicCommands();
        Commands.Handle(AppCommands.ResetLayout, new RelayCommand(Workbench.ResetLayout));
        Commands.Handle(AppCommands.Notifications, new RelayCommand(ShowNotificationList));
        Commands.Handle(AppCommands.Settings, new RelayCommand(() => SettingsPage.Open()));
        Commands.Handle(AppCommands.SimulatorSettings, new RelayCommand(() => SettingsPage.OpenSimulators()));
        Commands.Handle(AppCommands.ModelSettings, new RelayCommand(() => SettingsPage.OpenModels()));
        Commands.Handle(AppCommands.AgentSettings, new RelayCommand(() => SettingsPage.OpenAgents()));

        // Info and success toasts leave by themselves.
        var expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        expiry.Tick += (_, _) => ViewModel?.Notifications.ExpireDue();
        Opened += (_, _) => expiry.Start();
        Closed += (_, _) => expiry.Stop();

        _undo = new RelayCommand(Editor.Undo, () => Editor.CanUndo);
        _redo = new RelayCommand(Editor.Redo, () => Editor.CanRedo);
        Commands.Handle(AppCommands.Undo, _undo);
        Commands.Handle(AppCommands.Redo, _redo);
        Commands.Handle(AppCommands.PlacePart, new RelayCommand(FocusLibrarySearch));
        Commands.Handle(AppCommands.RepeatPlacement, new RelayCommand(() => Editor.RepeatPlacement()));
        Commands.Handle(AppCommands.AddSheet, new RelayCommand(Editor.AddSheet));
        _sheetUp = new RelayCommand(Editor.GoUp, () => Editor.CanGoUp);
        Commands.Handle(AppCommands.SheetUp, _sheetUp);
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SchematicEditorViewModel.Path))
            {
                _sheetUp.NotifyCanExecuteChanged();
            }
        };
        _inspect = new RelayCommand(FocusInspector, () => !Inspector.HasNothing);
        Commands.Handle(AppCommands.Inspect, _inspect);
        Inspector.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InspectorViewModel.HasNothing))
            {
                _inspect?.NotifyCanExecuteChanged();
            }
        };
        UpdateRail();
        Commands.Wire(this);
        ApplyTitleBar();
        registry.Changed += (_, _) => UpdateSearchShortcut();
        UpdateSearchShortcut();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
    }

    /// <summary>
    /// The plot that plot commands act on: the one with the keyboard focus, else the one on screen.
    /// </summary>
    private PlotView? ActivePlotView
    {
        get
        {
            if ((FocusManager?.GetFocusedElement() as Avalonia.Visual)?.FindAncestorOfType<PlotView>(includeSelf: true) is { } focused)
            {
                return focused;
            }

            return this.GetVisualDescendants().OfType<PlotView>().FirstOrDefault(v => v.IsEffectivelyVisible && v.DataContext is PlotViewModel);
        }
    }

    /// <summary>What <see cref="ActivePlotView"/> shows; without one on screen, the plot of the results.</summary>
    private PlotViewModel? ActivePlot => ActivePlotView?.DataContext as PlotViewModel ?? Results?.SelectedPlot;

    private static readonly (string Command, string Pane)[] PaneCommands =
    [
        (AppCommands.ShowSchematic, WorkbenchIds.SchematicDocument),
        (AppCommands.ShowResults, WorkbenchIds.Results),
        (AppCommands.ShowProject, WorkbenchIds.Project),
        (AppCommands.ShowLibrary, WorkbenchIds.Library),
        (AppCommands.ShowInspector, WorkbenchIds.Inspector),
        (AppCommands.ShowLog, WorkbenchIds.Log),
        (AppCommands.ShowProblems, WorkbenchIds.Problems),
        (AppCommands.ShowSimulation, WorkbenchIds.Simulation),
    ];

    /// <summary>How the top bar works on this platform.</summary>
    public TitleBarLayout TitleBarLayout { get; }

    /// <summary>The settings, shown over the window; <see cref="UseSettings"/> gives it the settings to save to.</summary>
    public SettingsViewModel SettingsPage { get; private set; }

    private readonly RelayCommand _zoomToFit;
    private readonly RelayCommand _zoomToCriticalPoint;
    private readonly RelayCommand? _undo;
    private readonly RelayCommand? _redo;
    private readonly RelayCommand? _inspect;
    private readonly RelayCommand? _sheetUp;

    /// <summary>The schematic document.</summary>
    public SchematicEditorViewModel Editor { get; }

    /// <summary>The Inspector pane.</summary>
    public InspectorViewModel Inspector { get; }

    /// <summary>The Simulation pane: profiles and their settings.</summary>
    public SimulationPaneViewModel Simulation { get; }

    /// <summary>Run and Cancel, and the run shown in the status bar.</summary>
    public RunViewModel Run { get; }

    /// <summary>The results: the last run's, or an opened run or file.</summary>
    public ResultsViewModel Results { get; }

    /// <summary>The runs kept in the project.</summary>
    public RunHistoryViewModel History { get; }

    /// <summary>The Project pane: sheets, simulations with their runs, and other result files.</summary>
    public ProjectPaneViewModel Project { get; }

    /// <summary>The Log pane: the simulator's output.</summary>
    public LogPaneViewModel Log { get; }

    /// <summary>Finds the simulator with an id, where the settings say or where it is installed.</summary>
    public Func<string, CancellationToken, Task<SimulatorChoice>> FindSimulator { get; set; }

    /// <summary>Finds the simulator Run uses: the project's.</summary>
    public Func<CancellationToken, Task<SimulatorChoice>> LocateSimulator { get; set; }

    /// <summary>The Problems pane.</summary>
    public ProblemsViewModel Problems { get; }

    /// <summary>The Library pane.</summary>
    public LibraryPaneViewModel LibraryPane { get; }

    /// <summary>The panes and their layout.</summary>
    public WorkbenchController Workbench { get; }

    /// <summary>What this window's commands do, and its shortcuts.</summary>
    public CommandRouter Commands { get; }

    public CommandPaletteViewModel PaletteViewModel { get; }

    public ShortcutSheetViewModel SheetViewModel { get; }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private object? PaneContext(string id) => id switch
    {
        WorkbenchIds.SchematicDocument => Editor,
        WorkbenchIds.Library => LibraryPane,
        WorkbenchIds.Inspector => Inspector,
        WorkbenchIds.Simulation => Simulation,
        WorkbenchIds.Log => Log,
        WorkbenchIds.Results => Results,
        WorkbenchIds.Problems => Problems,
        WorkbenchIds.Project => Project,
        _ => DataContext,
    };

    /// <summary>
    /// Adds an installed library (LTspice's) to the Library pane and its models to the Inspector's model picker,
    /// then scans it in the background; its parts stream into the pane. It takes the place of one with the same id, such
    /// as the stand-in used while LTspice is not installed.
    /// </summary>
    public Task AddLibraryAsync(Melange.Library.Sources.ILibrarySource source, Func<string, IReadOnlyList<string>>? models = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Editor.Library.Replace(source);
        if (models is not null)
        {
            var previous = Inspector.LibraryModels;
            Inspector.LibraryModels = type => [.. (previous?.Invoke(type) ?? []), .. models(type)];
        }

        Editor.LibraryChanged();
        return ScanAsync();

        async Task ScanAsync()
        {
            await Task.Run(() => Editor.Library.ScanAsync()).ConfigureAwait(true);
            Editor.LibraryChanged();
        }
    }

    /// <summary>Shows the Inspector with the keyboard in its first field.</summary>
    private void FocusInspector()
    {
        Workbench.Show(WorkbenchIds.Inspector);
        WhenShown<InspectorPane>(pane => pane.FocusFirstField());
    }

    /// <summary>Runs <paramref name="action"/> on the pane now if it is shown, else once Dock has built it.</summary>
    private void WhenShown<T>(Action<T> action)
        where T : Control
    {
        T? Find() => this.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.IsEffectivelyVisible);
        if (Find() is { } shown)
        {
            action(shown);
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (Find() is { } later)
            {
                action(later);
            }
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Shows the Library pane with the keyboard in its search box.</summary>
    private void FocusLibrarySearch()
    {
        Workbench.Show(WorkbenchIds.Library);
        WhenShown<LibraryPane>(pane => pane.FocusSearch());
    }

    /// <summary>
    /// Saves the settings page's choices to <paramref name="settings"/> and applies its interface size. The page offers
    /// to install LTspice with <paramref name="ltspiceSetup"/>, ngspice with <paramref name="ngspiceSetup"/>, OpenVAF with
    /// <paramref name="openVafSetup"/>, a C++ compiler with <paramref name="cppSetup"/>, Verilator with <paramref name="verilatorSetup"/> and GHDL with <paramref name="ghdlSetup"/>.
    /// </summary>
    public void UseSettings(SettingsService settings, SimulatorSetupViewModel? ltspiceSetup = null, SimulatorSetupViewModel? ngspiceSetup = null, SimulatorSetupViewModel? openVafSetup = null, SimulatorSetupViewModel? cppSetup = null, SimulatorSetupViewModel? verilatorSetup = null, SimulatorSetupViewModel? ghdlSetup = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        Run.LiveOptions = () => new SimulationRunOptions
        {
            LiveResults = settings.Current.PlotDuringRuns,
            LiveInterval = TimeSpan.FromMilliseconds(settings.Current.PlotInterval),
            LiveMaxBytes = (long)settings.Current.PlotLimit << 20,
        };
        SettingsOverlay.DataContext = SettingsPage = WatchScale(new SettingsViewModel(Commands.Registry, settings, FindInstallationAsync, ltspiceSetup, ngspiceSetup, openVafSetup, cppSetup, verilatorSetup, ghdlSetup));
        SettingsPage.Updates = Updates;
        SettingsPage.Agents = Agents;
        SettingsPage.Models.AddFiles = PickModelsAsync;
        SettingsPage.Models.AddFolder = PickModelFolderAsync;
        SettingsPage.Models.RemoveLibrary = RemoveModelsAsync;
        foreach (var setup in new[] { ltspiceSetup, ngspiceSetup, openVafSetup, cppSetup, verilatorSetup, ghdlSetup }.OfType<SimulatorSetupViewModel>())
        {
            setup.OpenPage = page => Launcher.LaunchUriAsync(page);
        }

        ApplyScale();
    }

    private SettingsService? _settings;
    private readonly VerilogAModels _verilogA;
    private readonly CodeBlocks _code;

    /// <summary>The installation of a simulator Run would use, or of a compiler, for the settings page.</summary>
    private async Task<Melange.Simulation.SimulatorInstallation?> FindInstallationAsync(string simulator, CancellationToken cancellationToken) =>
        simulator switch
        {
            OpenVafLocator.ToolId => (await Task.Run(() => _verilogA.Compiler.DetectAsync(cancellationToken), cancellationToken).ConfigureAwait(false)).FirstOrDefault(),
            CppLocator.ToolId => await Task.Run(() => _code.Compiler.DetectAsync(cancellationToken), cancellationToken).ConfigureAwait(false),
            VerilatorLocator.ToolId => await Task.Run(() => _code.Verilator.DetectAsync(cancellationToken), cancellationToken).ConfigureAwait(false),
            GhdlLocator.ToolId => await Task.Run(() => _code.Ghdl.DetectAsync(cancellationToken), cancellationToken).ConfigureAwait(false),
            _ => (await FindSimulator(simulator, cancellationToken).ConfigureAwait(false)).Installation,
        };

    private Task<SimulatorChoice> FindSimulatorAsync(string simulator, CancellationToken cancellationToken)
    {
        var backend = KnownSimulators.Create(simulator, _settings?.Current);
        return Task.Run(
            async () =>
            {
                var found = await backend.DetectAsync(cancellationToken).ConfigureAwait(false);
                return new SimulatorChoice(backend, found.FirstOrDefault());
            },
            cancellationToken);
    }

    /// <summary>
    /// The start page covers the panes until there is something to do in them: a project, results, an edit, or a pane the
    /// user asks for.
    /// </summary>
    private void InitializeStartPage()
    {
        void Leave() => StartPage.IsVisible = false;
        Results.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ResultsViewModel.Current) && Results.Current is not null)
            {
                Leave();
            }
        };
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SchematicEditorViewModel.Session) or nameof(SchematicEditorViewModel.Tool)
                || (e.PropertyName == nameof(SchematicEditorViewModel.IsDirty) && Editor.IsDirty))
            {
                Leave();
            }
        };
        Workbench.PaneShown += (_, _) => Leave();
    }

    /// <summary>Shows a run kept in the project.</summary>
    private async Task OpenRunAsync(RunRecord run)
    {
        if (await Results.OpenRunAsync(run).ConfigureAwait(true) is { } why)
        {
            ViewModel?.Notifications.Error("Run not opened", why);
        }
    }

    /// <summary>The netlist a run's profile gives with the circuit as it is now; null when the profile is gone.</summary>
    private NetlistArtifact? NetlistOf(RunRecord run) =>
        Editor.Session.FindProfile(run.Profile) is { } profile
            ? new NetlistService(Editor.Library).Netlist(Editor.Session.Schematic, profile, KnownSimulators.Of(run.Info.SimulatorId).Dialect, Editor.ProjectName).Artifact
            : null;

    private void UpdateResultsText()
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.ResultsText = Results.StatusText;

            // Without a project, the window is about the file it shows.
            var hasProject = Editor.Session.Path is not null || Editor.IsDirty;
            viewModel.ResultTitle = !hasProject && Results.Current is { Source: ResultsSource.File } file ? file.Profile : null;
        }
    }

    /// <summary>Opens a file or folder with the program the system picks (the netlist, a run folder).</summary>
    private async Task OpenWithSystemAsync(string path)
    {
        var launched = Directory.Exists(path)
            ? await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path)).ConfigureAwait(true)
            : await Launcher.LaunchFileInfoAsync(new FileInfo(path)).ConfigureAwait(true);
        if (!launched)
        {
            ViewModel?.Notifications.Error("Could not open it", path);
        }
    }

    /// <summary>Runs the toast's offered command and takes the toast away.</summary>
    private void OnNotificationAction(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is Notification { Action: { } action } notification)
        {
            ViewModel?.Notifications.Dismiss(notification);
            Commands.Execute(action.CommandId);
        }
    }

    private SettingsViewModel WatchScale(SettingsViewModel page)
    {
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.UiScale) && page == SettingsPage)
            {
                ApplyScale();
            }
        };
        return page;
    }

    private void ApplyScale()
    {
        var scale = SettingsPage.UiScale;
        ScaleRoot.LayoutTransform = scale == 1.0 ? null : new ScaleTransform(scale, scale);
        FitTitleBar(scale);
    }

    /// <summary>
    /// Keeps the drawn title bar and the system's caption buttons together at every interface size: the bar is scaled
    /// with the content, while the area Avalonia reserves for the buttons, and the buttons' own width, are not.
    /// </summary>
    private void FitTitleBar(double scale)
    {
        var layout = TitleBarLayout;
        TitleBarGrid.ColumnDefinitions[0].Width = new GridLength(layout.LeftInset / scale);
        TitleBarGrid.ColumnDefinitions[5].Width = new GridLength(layout.RightInset / scale);
        ExtendClientAreaTitleBarHeightHint = layout.IsDrawn ? layout.Height * scale : -1;
        FitCaptionButtons();
        FitSearchBox();
    }

    /// <summary>Shows only the search box's icon when its words would go under the caption buttons.</summary>
    private void FitSearchBox()
    {
        const double full = 296;
        var taken = TitleBarGrid.ColumnDefinitions[0].Width.Value + TitleBarGrid.ColumnDefinitions[5].Width.Value
            + new Control[] { TitleIcon, MainMenu, RunControls }.Where(c => c.IsVisible).Sum(c => c.DesiredSize.Width);
        SearchBox.Classes.Set("narrow", TitleBarGrid.Bounds.Width > 0 && TitleBarGrid.Bounds.Width - taken < full);
    }

    /// <summary>The title text of Avalonia's drawn window decorations, once found (see <see cref="FitDecorations"/>).</summary>
    private Control? _decorationsTitle;

    /// <summary>The panel with the caption buttons of Avalonia's drawn window decorations, once found.</summary>
    private Panel? _captionButtons;

    /// <summary>
    /// With the client area extended into the title bar, Avalonia's drawn window decorations draw the window title at the
    /// top left, in a layer above the window's content: over the icon and the menu. The top bar draws the title itself
    /// (TitleText, centred), so the decorations keep only their caption buttons. Their template sets the visibility of
    /// the title part itself, above any style and regardless of TitleBarDecorations, so a local value hides it; the part
    /// is looked up again when the decorations are rebuilt. Their caption buttons are 30 px high at the top of the window
    /// whatever the title bar's height, so they are given the bar's height, as in other Windows apps.
    /// </summary>
    private void FitDecorations(object? sender = null, EventArgs? e = null)
    {
        if (_decorationsTitle is { } title && title.GetVisualAncestors().Contains(this.GetVisualParent()))
        {
            return;
        }

        // The decorations are layers beside the window in its host; search those, not the window's own content.
        var parts = this.GetVisualParent()?.GetVisualChildren()
            .Where(layer => layer != this)
            .SelectMany(layer => layer.GetVisualDescendants())
            .OfType<Control>()
            .ToList() ?? [];
        _decorationsTitle = parts.Find(c => c.Name == DecorationsTitlePart);
        if (_decorationsTitle is not null)
        {
            _decorationsTitle.IsVisible = false;
        }

        _captionButtons = parts.Find(c => c.Name == DecorationsButtonsPart) as Panel;
        FitCaptionButtons();
    }

    private void FitCaptionButtons()
    {
        foreach (var button in _captionButtons?.Children ?? [])
        {
            button.Height = ExtendClientAreaTitleBarHeightHint;
        }
    }

    /// <summary>The name of the title text part in Avalonia's drawn window decorations.</summary>
    private const string DecorationsTitlePart = "PART_TitleTextPanel";

    /// <summary>The name of the panel with the caption buttons in Avalonia's drawn window decorations.</summary>
    private const string DecorationsButtonsPart = "PART_OverlayPanel";

    private void ApplyTitleBar()
    {
        var layout = TitleBarLayout;
        TitleBar.Height = layout.Height;
        ExtendClientAreaToDecorationsHint = layout.IsDrawn;
        FitTitleBar(SettingsPage.UiScale);
        foreach (var control in new Control[] { TitleBarGrid, MainMenu, RunControls })
        {
            control.SizeChanged += (_, _) => FitSearchBox();
        }

        LayoutUpdated -= FitDecorations;
        if (layout.IsDrawn)
        {
            LayoutUpdated += FitDecorations;
        }

        // A native title bar shows the icon and title already; on macOS the traffic lights take their place.
        TitleIcon.IsVisible = layout.IsDrawn && layout.LeftInset == 0;
        TitleText.IsVisible = layout.IsDrawn;

        if (layout.HasNativeMenu)
        {
            MainMenu.IsVisible = false;
            NativeMenu.SetMenu(this, NativeMenus.FromMenu(MainMenu, FileItems));
        }
    }

    private IEnumerable<NativeMenuItemBase>? FileItems(MenuItem item) =>
        item == ExamplesMenu ? ViewModel is { } model ? model.Examples.Select(e => new NativeMenuItem(e.Title) { Command = model.OpenExampleCommand, CommandParameter = e }).ToList() : []
        : item != RecentMenu ? null
        : ViewModel is { } viewModel ? viewModel.RecentFiles.Select(path => new NativeMenuItem(path) { Command = viewModel.OpenRecentCommand, CommandParameter = path }).ToList()
        : [];

    private void UpdateSearchShortcut() =>
        SearchShortcut.Text = Commands.Registry.PrimaryShortcut(AppCommands.CommandPalette) is { } shortcut ? Gestures.Display(shortcut) : string.Empty;

    private void ShowNotificationList()
    {
        if (NotificationsButton.Flyout is { IsOpen: false } flyout)
        {
            flyout.ShowAt(NotificationsButton);
        }
    }

    private void OnNotificationListOpened(object? sender, EventArgs e) => ViewModel?.Notifications.MarkAllRead();

    private void OnClearNotifications(object? sender, RoutedEventArgs e) => ViewModel?.Notifications.Clear();

    private void UpdateRail()
    {
        var active = Workbench.ActiveLeftTool;
        RailProject.Classes.Set("active", active == WorkbenchIds.Project);
        RailLibrary.Classes.Set("active", active == WorkbenchIds.Library);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // The popups leave the keys they do not use alone instead of handling them: Windows makes no text of a handled key press.
        if (SettingsOverlay.IsVisible || WaveformOverlay.IsVisible || ModelOverlay.IsVisible || PartOverlay.IsVisible)
        {
            return;
        }

        if (!e.Handled && Commands.TryHandle(e.Key, e.KeyModifiers, FocusManager?.GetFocusedElement()))
        {
            e.Handled = true;
        }
    }

    private static string? DroppedFile(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p is not null);

    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = DroppedFile(e) is null ? DragDropEffects.None : DragDropEffects.Copy;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && DroppedFile(e) is { } path)
        {
            if (ImportedModels.IsModelFile(path) || Directory.Exists(path))
            {
                await ImportModelsAsync([path]).ConfigureAwait(true);
                return;
            }

            await viewModel.OpenAsync(path).ConfigureAwait(true);
        }
    }


}
