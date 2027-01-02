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
    public const string NewPart = "file.newPart";
    public const string ImportModels = "file.importModels";
    public const string Save = "file.save";
    public const string SaveAs = "file.saveAs";
    public const string ExportSchematic = "file.exportSchematic";
    public const string ExportLTspice = "file.exportLTspice";
    public const string ExportPlot = "plot.exportImage";
    public const string ExportCsv = "plot.exportCsv";
    public const string ExportTouchstone = "plot.exportTouchstone";
    public const string Exit = "file.exit";
    public const string ZoomToFit = "view.zoomToFit";
    public const string FrameTime = "view.frameTime";
    public const string ToggleCursors = "plot.toggleCursors";
    public const string ToggleLogX = "plot.toggleLogX";
    public const string ToggleBodePanes = "plot.toggleBodePanes";
    public const string ToggleNyquist = "plot.toggleNyquist";
    public const string ZoomToCriticalPoint = "plot.zoomToCriticalPoint";
    public const string ToggleSpectrum = "plot.toggleSpectrum";
    public const string ToggleEveryRun = "plot.toggleEveryRun";
    public const string CommandPalette = "view.commandPalette";
    public const string ShortcutSheet = "help.shortcuts";
    public const string CheckForUpdates = "help.checkForUpdates";
    public const string RestartToUpdate = "help.restartToUpdate";
    public const string ShowSchematic = "view.showSchematic";
    public const string ShowResults = "view.showResults";
    public const string ShowProject = "view.showProject";
    public const string ShowLibrary = "view.showLibrary";
    public const string ShowInspector = "view.showInspector";
    public const string ShowSimulation = "view.showSimulation";
    public const string ShowLog = "view.showLog";
    public const string ShowProblems = "view.showProblems";
    public const string MaximizeSchematic = "view.maximizeSchematic";
    public const string MaximizeResults = "view.maximizeResults";
    public const string ResetLayout = "view.resetLayout";
    public const string Undo = "edit.undo";
    public const string Redo = "edit.redo";
    public const string Cut = "edit.cut";
    public const string Copy = "edit.copy";
    public const string Paste = "edit.paste";
    public const string Duplicate = "edit.duplicate";
    public const string Delete = "edit.delete";
    public const string SelectAll = "edit.selectAll";
    public const string Rotate = "edit.rotate";
    public const string MirrorX = "edit.mirrorX";
    public const string MirrorY = "edit.mirrorY";
    public const string SelectTool = "schematic.select";
    public const string WireTool = "schematic.wire";
    public const string LabelTool = "schematic.label";
    public const string GroundTool = "schematic.ground";
    public const string BusTapTool = "schematic.bus-tap";
    public const string PortTool = "schematic.port";
    public const string TextTool = "schematic.text";
    public const string DirectiveTool = "schematic.directive";
    public const string ProbeTool = "schematic.probe";
    public const string PlacePart = "schematic.placePart";
    public const string RepeatPlacement = "schematic.repeatPlacement";
    public const string Inspect = "schematic.inspect";
    public const string AddSheet = "schematic.addSheet";
    public const string SheetUp = "schematic.sheetUp";
    public const string Notifications = "view.notifications";
    public const string Settings = "app.settings";
    public const string SimulatorSettings = "app.settings.simulators";
    public const string ModelSettings = "app.settings.models";
    public const string AgentSettings = "app.settings.agents";
    public const string Run = "simulation.run";
    public const string CancelRun = "simulation.cancel";

    /// <summary>The basic parts with a button above the schematic: the command that places each, and its name in Melange's own library.</summary>
    public static IReadOnlyList<(string Command, string Part)> BasicParts { get; } =
    [
        ("part.resistor", "resistor"),
        ("part.capacitor", "capacitor"),
        ("part.inductor", "inductor"),
        ("part.diode", "diode"),
        ("part.voltage", "voltage"),
        ("part.current", "current"),
        ("part.npn", "npn"),
        ("part.pnp", "pnp"),
        ("part.nmos", "nmos"),
        ("part.pmos", "pmos"),
    ];

    public static IReadOnlyList<CommandInfo> All { get; } =
    [
        new(New, "New project", "File", "Ctrl+N", "FilePlus"),
        new(Open, "Open…", "File", "Ctrl+O", "FolderOpen"),
        new(ImportLTspice, "Import LTspice schematic…", "File"),
        new(NewPart, "New part…", "File", icon: "Plus"),
        new(ImportModels, "Import model file…", "File"),
        new(Save, "Save project", "File", "Ctrl+S", "Save"),
        new(SaveAs, "Save project as…", "File", "Ctrl+Shift+S"),
        new(ExportSchematic, "Export schematic as PDF or image…", "File"),
        new(ExportLTspice, "Export as LTspice schematic…", "File"),
        new(ExportPlot, "Export plot as image or PDF…", "Plot"),
        new(ExportCsv, "Export plotted data as CSV…", "Plot"),
        new(ExportTouchstone, "Export S-parameters as Touchstone…", "Plot"),
        new(Settings, "Settings", "File", "Ctrl+OemComma", "Settings"),
        new(SimulatorSettings, "Set up simulators", "File"),
        new(ModelSettings, "Model libraries", "File"),
        new(AgentSettings, "AI agents", "File"),
        new(Exit, "Exit", "File", "Ctrl+Q"),
        new(ZoomToFit, "Zoom to fit", "View", "Home", "Scan"),
        new(FrameTime, "Show frame time", "View", "F12"),
        new(ToggleCursors, "Measurement cursors", "Plot", "C", "Crosshair"),
        new(ToggleLogX, "Logarithmic x axis", "Plot", "L"),
        new(ToggleBodePanes, "Magnitude and phase in two panes", "Plot", icon: "Rows2"),
        new(ToggleNyquist, "Nyquist plot, or Smith chart of S-parameters", "Plot", "N", "Orbit"),
        new(ZoomToCriticalPoint, "Zoom to the critical point of the Nyquist plot", "Plot", icon: "LocateFixed"),
        new(ToggleSpectrum, "Spectrum (FFT) and distortion", "Plot", "F", "AudioLines"),
        new(ToggleEveryRun, "Every run of a tolerance analysis", "Plot", icon: "ChartArea"),
        new(CommandPalette, "Command palette", "View", ["Ctrl+Shift+P", "Ctrl+K"], "Search"),
        new(ShortcutSheet, "Keyboard shortcuts", "Help", ["Shift+OemQuestion", "Ctrl+F1"], "Keyboard"),
        new(CheckForUpdates, "Check for updates…", "Help"),
        new(RestartToUpdate, "Restart to update Melange", "Help"),

        // Panes, numbered like the tool windows of JetBrains IDEs.
        new(ShowResults, "Show Results", "View", "Alt+D1", "ChartLine"),
        new(ShowSchematic, "Show Schematic", "View", "Alt+D8", "Cpu"),
        new(ShowProject, "Show Project", "View", "Alt+D2", "Folder"),
        new(ShowLibrary, "Show Library", "View", "Alt+D3", "BookOpen"),
        new(ShowInspector, "Show Inspector", "View", "Alt+D4", "Info"),
        new(ShowLog, "Show Log", "View", "Alt+D5", "Terminal"),
        new(ShowProblems, "Show Problems", "View", "Alt+D6", "TriangleExclamationPoint"),
        new(ShowSimulation, "Show Simulation setup", "View", "Alt+D7", "Activity"),
        new(MaximizeSchematic, "Maximize or restore the schematic", "View", icon: "Maximize2"),
        new(MaximizeResults, "Maximize or restore the results", "View", icon: "Maximize2"),
        new(ResetLayout, "Reset layout", "View"),
        new(Notifications, "Notifications", "View", icon: "Bell"),

        new(Undo, "Undo", "Edit", "Ctrl+Z", "Undo2"),
        new(Redo, "Redo", "Edit", ["Ctrl+Y", "Ctrl+Shift+Z"], "Redo2"),
        new(Cut, "Cut", "Edit", icon: "Scissors") { ViewKey = "Ctrl+X" },
        new(Copy, "Copy", "Edit", icon: "Copy") { ViewKey = "Ctrl+C" },
        new(Paste, "Paste", "Edit", icon: "ClipboardPaste") { ViewKey = "Ctrl+V" },
        new(Duplicate, "Duplicate", "Edit") { ViewKey = "Ctrl+D" },
        new(Delete, "Delete", "Edit", icon: "Trash") { ViewKey = "Delete" },
        new(SelectAll, "Select all", "Edit") { ViewKey = "Ctrl+A" },
        new(Rotate, "Rotate", "Edit", icon: "RotateCw") { ViewKey = "R" },
        new(MirrorX, "Mirror left to right", "Edit") { ViewKey = "X" },
        new(MirrorY, "Mirror top to bottom", "Edit") { ViewKey = "Y" },
        new(SelectTool, "Select", "Schematic", icon: "MousePointer2") { ViewKey = "Escape" },
        new(WireTool, "Wire", "Schematic", icon: "Spline") { ViewKey = "W" },
        new(LabelTool, "Net label", "Schematic", icon: "Tag") { ViewKey = "L" },
        new(GroundTool, "Ground", "Schematic", icon: "Ground") { ViewKey = "P" },
        new(BusTapTool, "Bus tap", "Schematic", icon: "BusTap") { ViewKey = "U" },
        new(PortTool, "Port", "Schematic", icon: "Port") { ViewKey = "H" },
        new(TextTool, "Text", "Schematic", icon: "Text") { ViewKey = "T" },
        new(DirectiveTool, "SPICE directive", "Schematic", icon: "Directive") { ViewKey = "S" },
        new(ProbeTool, "Probe voltages and currents", "Schematic", icon: "Probe") { ViewKey = "B" },
        new("part.resistor", "Resistor", "Place", icon: "Resistor"),
        new("part.capacitor", "Capacitor", "Place", icon: "Capacitor"),
        new("part.inductor", "Inductor", "Place", icon: "Inductor"),
        new("part.diode", "Diode", "Place", icon: "Diode"),
        new("part.voltage", "Voltage source", "Place", icon: "VoltageSource"),
        new("part.current", "Current source", "Place", icon: "CurrentSource"),
        new("part.npn", "NPN transistor", "Place", icon: "Transistor"),
        new("part.pnp", "PNP transistor", "Place", icon: "TransistorPnp"),
        new("part.nmos", "N-channel MOSFET", "Place", icon: "Mosfet"),
        new("part.pmos", "P-channel MOSFET", "Place", icon: "MosfetP"),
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
