using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        Commands = new CommandRouter(registry);
        Commands.Handle(AppCommands.Open, new RelayCommand(() => ViewModel?.OpenCommand.Execute(null)));
        Commands.Handle(AppCommands.Exit, new RelayCommand(Close));
        Commands.Handle(AppCommands.ZoomToFit, new RelayCommand(() => ViewModel?.RequestZoomToFit(), () => ViewModel?.SelectedPlot?.HasScale == true));
        Commands.Handle(AppCommands.FrameTime, new RelayCommand(() => ViewModel!.ShowFrameTime = !ViewModel.ShowFrameTime, () => ViewModel is not null));
        Commands.Handle(AppCommands.ToggleCursors, new RelayCommand(
            () => ViewModel!.SelectedPlot!.ShowCursors = !ViewModel.SelectedPlot.ShowCursors,
            () => ViewModel?.SelectedPlot?.HasScale == true));
        Commands.Handle(AppCommands.ToggleLogX, new RelayCommand(
            () => ViewModel!.SelectedPlot!.XLogarithmic = !ViewModel.SelectedPlot.XLogarithmic,
            () => ViewModel?.SelectedPlot?.CanUseLogX == true));
        PaletteViewModel = new CommandPaletteViewModel(
            Commands,
            () => ViewModel?.RecentFiles ?? (IReadOnlyList<string>)[],
            path => ViewModel?.OpenRecentCommand.Execute(path));
        Palette.DataContext = PaletteViewModel;
        Commands.Handle(AppCommands.CommandPalette, new RelayCommand(PaletteViewModel.Open));
        SheetViewModel = new ShortcutSheetViewModel(Commands);
        Sheet.DataContext = SheetViewModel;
        Commands.Handle(AppCommands.ShortcutSheet, new RelayCommand(SheetViewModel.Open));
        SettingsPage = WatchScale(new SettingsViewModel(registry));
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
        DataContextChanged += (_, _) => Workbench.RefreshContexts();
        foreach (var (command, pane) in PaneCommands)
        {
            Commands.Handle(command, new RelayCommand(() => Workbench.Show(pane)));
        }

        Commands.Handle(AppCommands.ResetLayout, new RelayCommand(Workbench.ResetLayout));
        Commands.Handle(AppCommands.Notifications, new RelayCommand(ShowNotificationList));
        Commands.Handle(AppCommands.Settings, new RelayCommand(() => Workbench.Show(WorkbenchIds.Settings)));

        // Info and success toasts leave by themselves.
        var expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        expiry.Tick += (_, _) => ViewModel?.Notifications.ExpireDue();
        Opened += (_, _) => expiry.Start();
        Closed += (_, _) => expiry.Stop();
        UpdateRail();
        Commands.Wire(this);
        ApplyTitleBar();
        registry.Changed += (_, _) => UpdateSearchShortcut();
        UpdateSearchShortcut();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
    }

    private static readonly (string Command, string Pane)[] PaneCommands =
    [
        (AppCommands.ShowResults, WorkbenchIds.Results),
        (AppCommands.ShowProject, WorkbenchIds.Project),
        (AppCommands.ShowLibrary, WorkbenchIds.Library),
        (AppCommands.ShowInspector, WorkbenchIds.Inspector),
        (AppCommands.ShowLog, WorkbenchIds.Log),
        (AppCommands.ShowProblems, WorkbenchIds.Problems),
    ];

    private static readonly Dictionary<string, EmptyStateViewModel> EmptyStates = new(StringComparer.Ordinal)
    {
        [WorkbenchIds.Project] = new("Folder", "No project open", "Projects with schematics and simulation setups come in a later version."),
        [WorkbenchIds.Library] = new("BookOpen", "No libraries yet", "Component libraries will be listed here."),
        [WorkbenchIds.Inspector] = new("Info", "Nothing selected", "Select a component or a trace to see its properties."),
        [WorkbenchIds.Log] = new("Terminal", "No output", "Simulator output is shown here while a simulation runs."),
        [WorkbenchIds.Problems] = new("TriangleExclamationPoint", "No problems", "Errors and warnings from the last simulation are listed here."),
    };

    /// <summary>How the top bar works on this platform.</summary>
    public TitleBarLayout TitleBarLayout { get; }

    /// <summary>The settings page; <see cref="UseSettings"/> gives it the settings to save to.</summary>
    public SettingsViewModel SettingsPage { get; private set; }

    /// <summary>The panes and their layout.</summary>
    public WorkbenchController Workbench { get; }

    /// <summary>What this window's commands do, and its shortcuts.</summary>
    public CommandRouter Commands { get; }

    public CommandPaletteViewModel PaletteViewModel { get; }

    public ShortcutSheetViewModel SheetViewModel { get; }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private object? PaneContext(string id) =>
        id == WorkbenchIds.Settings ? SettingsPage
        : EmptyStates.TryGetValue(id, out var state) ? state
        : DataContext;

    /// <summary>Saves the settings page's choices to <paramref name="settings"/> and applies its interface size.</summary>
    public void UseSettings(SettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SettingsPage = WatchScale(new SettingsViewModel(Commands.Registry, settings));
        Workbench.RefreshContexts();
        ApplyScale();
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
    }

    private void ApplyTitleBar()
    {
        var layout = TitleBarLayout;
        TitleBar.Height = layout.Height;
        TitleBarGrid.ColumnDefinitions[0].Width = new GridLength(layout.LeftInset);
        TitleBarGrid.ColumnDefinitions[5].Width = new GridLength(layout.RightInset);
        ExtendClientAreaToDecorationsHint = layout.IsDrawn;
        ExtendClientAreaTitleBarHeightHint = layout.IsDrawn ? layout.Height : -1;

        // A native title bar shows the icon and title already; on macOS the traffic lights take their place.
        TitleIcon.IsVisible = layout.IsDrawn && layout.LeftInset == 0;
        TitleText.IsVisible = layout.IsDrawn;

        if (layout.HasNativeMenu)
        {
            MainMenu.IsVisible = false;
            NativeMenu.SetMenu(this, NativeMenus.FromMenu(MainMenu, RecentItems));
        }
    }

    private IEnumerable<NativeMenuItemBase>? RecentItems(MenuItem item) =>
        item != RecentMenu ? null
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
        RailResults.Classes.Set("active", active == WorkbenchIds.Results);
        RailProject.Classes.Set("active", active == WorkbenchIds.Project);
        RailLibrary.Classes.Set("active", active == WorkbenchIds.Library);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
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
            await viewModel.OpenAsync(path).ConfigureAwait(true);
        }
    }


}
