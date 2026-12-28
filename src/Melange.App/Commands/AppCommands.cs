using Melange.Application.Commands;

namespace Melange.App.Commands;

/// <summary>
/// The app's commands and their default shortcuts, close to KiCad and Altium where those have
/// one (docs/architecture/11-design-system.md). Every user action is one of these.
/// </summary>
public static class AppCommands
{
    public const string New = "file.new";
    public const string Open = "file.open";
    public const string ImportLTspice = "file.importLTspice";
    public const string Save = "file.save";
    public const string SaveAs = "file.saveAs";
    public const string ExportSchematic = "file.exportSchematic";
    public const string ExportLTspice = "file.exportLTspice";
    public const string ExportPlot = "plot.exportImage";
    public const string ExportCsv = "plot.exportCsv";
    public const string Exit = "file.exit";
    public const string ZoomToFit = "view.zoomToFit";
    public const string FrameTime = "view.frameTime";
    public const string ToggleCursors = "plot.toggleCursors";
    public const string ToggleLogX = "plot.toggleLogX";
    public const string ToggleBodePanes = "plot.toggleBodePanes";
    public const string ToggleSpectrum = "plot.toggleSpectrum";
    public const string ToggleEveryRun = "plot.toggleEveryRun";
    public const string CommandPalette = "view.commandPalette";
    public const string ShortcutSheet = "help.shortcuts";
    public const string ShowResults = "view.showResults";
    public const string ShowProject = "view.showProject";
    public const string ShowLibrary = "view.showLibrary";
    public const string ShowInspector = "view.showInspector";
    public const string ShowSimulation = "view.showSimulation";
    public const string ShowSimulationResults = "view.showSimulationResults";
    public const string ShowLog = "view.showLog";
    public const string ShowProblems = "view.showProblems";
    public const string ResetLayout = "view.resetLayout";
    public const string Undo = "edit.undo";
    public const string Redo = "edit.redo";
    public const string PlacePart = "schematic.placePart";
    public const string RepeatPlacement = "schematic.repeatPlacement";
    public const string Inspect = "schematic.inspect";
    public const string AddSheet = "schematic.addSheet";
    public const string SheetUp = "schematic.sheetUp";
    public const string Notifications = "view.notifications";
    public const string Settings = "app.settings";
    public const string Run = "simulation.run";
    public const string CancelRun = "simulation.cancel";

    public static IReadOnlyList<CommandInfo> All { get; } =
    [
        new(New, "New project", "File", "Ctrl+N", "FilePlus"),
        new(Open, "Open…", "File", "Ctrl+O", "FolderOpen"),
        new(ImportLTspice, "Import LTspice schematic…", "File"),
        new(Save, "Save project", "File", "Ctrl+S", "Save"),
        new(SaveAs, "Save project as…", "File", "Ctrl+Shift+S"),
        new(ExportSchematic, "Export schematic as PDF or image…", "File"),
        new(ExportLTspice, "Export as LTspice schematic…", "File"),
        new(ExportPlot, "Export plot as image or PDF…", "Plot"),
        new(ExportCsv, "Export plotted data as CSV…", "Plot"),
        new(Settings, "Settings", "File", "Ctrl+OemComma", "Settings"),
        new(Exit, "Exit", "File", "Ctrl+Q"),
        new(ZoomToFit, "Zoom to fit", "View", "Home", "Scan"),
        new(FrameTime, "Show frame time", "View", "F12"),
        new(ToggleCursors, "Measurement cursors", "Plot", "C", "Crosshair"),
        new(ToggleLogX, "Logarithmic x axis", "Plot", "L"),
        new(ToggleBodePanes, "Magnitude and phase in two panes", "Plot", icon: "Rows2"),
        new(ToggleSpectrum, "Spectrum (FFT) and distortion", "Plot", "F", "AudioLines"),
        new(ToggleEveryRun, "Every run of a tolerance analysis", "Plot", icon: "ChartArea"),
        new(CommandPalette, "Command palette", "View", ["Ctrl+Shift+P", "Ctrl+K"], "Search"),
        new(ShortcutSheet, "Keyboard shortcuts", "Help", ["Shift+OemQuestion", "Ctrl+F1"], "Keyboard"),

        // Panes, numbered like the tool windows of JetBrains IDEs.
        new(ShowResults, "Show Results", "View", "Alt+D1", "ChartLine"),
        new(ShowProject, "Show Project", "View", "Alt+D2", "Folder"),
        new(ShowLibrary, "Show Library", "View", "Alt+D3", "BookOpen"),
        new(ShowInspector, "Show Inspector", "View", "Alt+D4", "Info"),
        new(ShowLog, "Show Log", "View", "Alt+D5", "Terminal"),
        new(ShowProblems, "Show Problems", "View", "Alt+D6", "TriangleExclamationPoint"),
        new(ShowSimulation, "Show Simulation", "View", "Alt+D7", "Activity"),
        new(ShowSimulationResults, "Show Simulation results", "View", "Alt+D8", "ChartLine"),
        new(ResetLayout, "Reset layout", "View"),
        new(Notifications, "Notifications", "View", icon: "Bell"),

        new(Undo, "Undo", "Edit", "Ctrl+Z", "Undo2"),
        new(Redo, "Redo", "Edit", ["Ctrl+Y", "Ctrl+Shift+Z"], "Redo2"),
        new(PlacePart, "Place part…", "Schematic", "A", "BookOpen"),
        new(RepeatPlacement, "Repeat last placement", "Schematic", "Insert"),
        new(Inspect, "Edit properties", "Schematic", "E", "Info"),
        new(AddSheet, "Add sheet", "Schematic", icon: "Plus"),
        new(SheetUp, "Go up to the parent sheet", "Schematic", "Alt+Up", "ChevronUp"),
        new(Run, "Run simulation", "Simulation", "F5", "Play"),
        new(CancelRun, "Cancel simulation", "Simulation", "Shift+F5", "Square"),
    ];

    /// <summary>A registry with every app command.</summary>
    public static CommandRegistry CreateRegistry()
    {
        var registry = new CommandRegistry();
        foreach (var command in All)
        {
            registry.Register(command);
        }

        return registry;
    }
}
