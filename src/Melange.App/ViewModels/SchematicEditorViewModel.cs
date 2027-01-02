using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.App.Services;
using Melange.Application;
using Melange.Application.Models;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;
using Melange.Simulation;

namespace Melange.App.ViewModels;

/// <summary>A sheet in the editor's sheet strip.</summary>
/// <param name="Id">The sheet.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsCurrent">Whether the editor shows it.</param>
/// <param name="CanPlace">Whether it can be a block on the sheet the editor shows.</param>
public sealed record SheetTab(ObjectId Id, string Name, bool IsCurrent, bool CanPlace);

/// <summary>
/// The schematic document: the sheet shown in the editor, its selection and tool, and the edits the canvas asks
/// for, applied through a <see cref="DocumentSession"/> so each one is an undo step. It starts with a new, untitled
/// project; <see cref="Load"/> switches to another one.
/// </summary>
public sealed partial class SchematicEditorViewModel : ObservableObject
{
    private PlaceTool? _lastPlacement;

    public SchematicEditorViewModel(LibraryCatalog library, DocumentSession? session = null)
    {
        Library = library ?? throw new ArgumentNullException(nameof(library));
        Session = session ?? NewSession();
        Session.Changed += OnSessionChanged;
        Refresh();
    }

    /// <summary>The open project.</summary>
    public DocumentSession Session { get; private set; }

    /// <summary>The project's file name without extension, or its name when it was never saved.</summary>
    public string ProjectName => Session.Path is { } path ? System.IO.Path.GetFileNameWithoutExtension(path) : Session.Project.Name;

    /// <summary>Whether the project has changes that are not in its file.</summary>
    public bool IsDirty => Session.IsDirty;

    /// <summary>The document tab's title: the project name, marked while there are unsaved changes.</summary>
    public string DocumentTitle => IsDirty ? $"{ProjectName} \u2022" : ProjectName;

    /// <summary>Switches to another project: a new one, one opened from a file or one recovered after a crash.</summary>
    public void Load(DocumentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session.Changed -= OnSessionChanged;
        Session = session;
        session.Changed += OnSessionChanged;
        Tool = null;
        Selection = new HashSet<ObjectId>();
        Path = BlockPath.Root;
        Sheet = null;
        Error = null;
        RunDiagnostics = [];
        ImportReport = [];
        OnPropertyChanged(nameof(Session));
        Refresh();
    }

    /// <summary>A new, untitled project with one empty sheet.</summary>
    public static DocumentSession NewSession()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main");
        return DocumentSession.New(new Project("Untitled") { Schematic = SchematicDocument.Empty.AddSheet(sheet) });
    }

    // Changed is raised on the thread that made the change; saves made off the UI thread come back to it.
    private void OnSessionChanged(object? sender, ProjectChangedEventArgs e)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Follow();
        }
        else
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Follow);
        }

        void Follow()
        {
            if (!e.Renamed.IsEmpty)
            {
                NamesChanged?.Invoke(this, e);
            }

            Refresh();
            if (!ReferenceEquals(e.Before.Schematic.Code, e.After.Schematic.Code) && CodeBlockChanges.Find(e.Before.Schematic, e.After.Schematic, Library) is { Count: > 0 } moved)
            {
                PinsMoved?.Invoke(this, moved);
            }
        }
    }

    /// <summary>Raised when code blocks on the sheets have other pins since their source changed, and connections were lost by that.</summary>
    public event EventHandler<IReadOnlyList<MovedPins>>? PinsMoved;

    /// <summary>Raised when nets or parts got other names, before anything else learns of the change.</summary>
    public event EventHandler<ProjectChangedEventArgs>? NamesChanged;

    public LibraryCatalog Library { get; }

    /// <summary>The parts of <see cref="Library"/> and of the project itself, and the document's sheets as blocks, for drawing and looking up parts.</summary>
    [ObservableProperty]
    public partial BlockCatalog Catalog { get; private set; } = null!;

    /// <summary>The sheet in the editor.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SheetTitle))]
    public partial Sheet? Sheet { get; private set; }

    /// <summary>The models the project has of its own.</summary>
    [ObservableProperty]
    public partial ImmutableList<ProjectModel> Models { get; private set; } = [];

    /// <summary>The library parts the project has a copy of.</summary>
    [ObservableProperty]
    public partial ImmutableList<ProjectPart> Parts { get; private set; } = [];

    /// <summary>The sources of the project's code blocks.</summary>
    [ObservableProperty]
    public partial ImmutableList<CodeFile> Code { get; private set; } = [];

    /// <summary>
    /// The blocks <see cref="Sheet"/> is seen through; the root for a top-level sheet. A sheet that several blocks use is
    /// one sheet, but its results differ per block.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoUp), nameof(SheetTitle))]
    public partial BlockPath Path { get; private set; } = BlockPath.Root;

    /// <summary>Where <see cref="Sheet"/> is inside other sheets, such as <c>Main / X1 / X2</c>; empty at the top level.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SheetTitle))]
    public partial string PathText { get; private set; } = "";

    /// <summary>All sheets, in document order.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<SheetTab> Sheets { get; private set; } = [];

    public bool CanGoUp => !Path.IsRoot;

    /// <summary>The sheet shown, with the blocks it was opened through: "Main" or "Main / X2".</summary>
    public string SheetTitle => CanGoUp ? PathText : Sheet?.Name ?? "";

    private (SchematicDocument Document, BlockPath Path, ParameterScope Scope)? _parameters;

    /// <summary>The parameters that values on the shown sheet can use.</summary>
    public ParameterScope Parameters
    {
        get
        {
            if (_parameters is not { } known || !ReferenceEquals(known.Document, Session.Schematic) || !known.Path.Equals(Path))
            {
                _parameters = known = (Session.Schematic, Path, ParameterScope.Of(Session.Schematic, Path));
            }

            return known.Scope;
        }
    }

    /// <summary>Shows a sheet, seen through the current blocks if they lead to it, else through the first ones that do.</summary>
    public void ShowSheet(ObjectId id)
    {
        if (id != Sheet?.Id && Session.Schematic.FindSheet(id) is not null)
        {
            Show(id, SheetHierarchy.Of(Session.Schematic).PathTo(id) ?? BlockPath.Root);
        }
    }

    /// <summary>Shows a sheet seen through the given blocks.</summary>
    public void ShowSheet(ObjectId id, BlockPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var document = Session.Schematic;
        if (document.FindSheet(id) is not null && (id != Sheet?.Id || !path.Equals(Path)) && LeadsTo(document, SheetHierarchy.Of(document), path, id))
        {
            Show(id, path);
        }
    }

    /// <summary>Shows the sheet of a block on the current sheet; false when <paramref name="id"/> is not such a block.</summary>
    public bool OpenBlock(ObjectId id)
    {
        if (Sheet?.Find(id) is not ComponentInstance { Definition.SheetId: { } target } || Session.Schematic.FindSheet(target) is null)
        {
            return false;
        }

        Show(target, Path.Enter(id));
        return true;
    }

    /// <summary>Goes back to the sheet the current block is on, with the block selected.</summary>
    public void GoUp()
    {
        if (Path.IsRoot || Session.Schematic.FindSheetOf(Path.Blocks[^1]) is not { } parent)
        {
            return;
        }

        var block = Path.Blocks[^1];
        Show(parent.Id, Path.Parent);
        Selection = new HashSet<ObjectId> { block };
    }

    /// <summary>Adds an empty sheet and shows it.</summary>
    public void AddSheet()
    {
        var names = Session.Schematic.Sheets.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var number = Enumerable.Range(2, names.Count + 1).First(n => !names.Contains($"Sheet {n}"));
        var sheet = new Sheet(ObjectId.NewId(), $"Sheet {number}");
        Apply(new AddSheet(sheet));
        ShowSheet(sheet.Id);
    }

    public void RenameSheet(ObjectId id, string name)
    {
        if (Session.Schematic.FindSheet(id) is { } sheet && sheet.Name != name.Trim())
        {
            Apply(new RenameSheet(id, name.Trim()));
        }
    }

    public void RemoveSheet(ObjectId id)
    {
        if (Session.Schematic.FindSheet(id) is { } sheet)
        {
            Apply(new RemoveSheet(id, sheet.Name));
        }
    }

    /// <summary>Starts placing a sheet as a block; it follows the pointer until Esc.</summary>
    public void StartPlacing(ObjectId sheet)
    {
        if (Session.Schematic.FindSheet(sheet) is { } target)
        {
            _lastPlacement = new PlaceTool(ComponentRef.ForSheet(sheet), "X", target.Name);
            Tool = _lastPlacement;
        }
    }

    private void Show(ObjectId id, BlockPath path)
    {
        // Leave the tool first: what it is in the middle of belongs to the old sheet.
        Tool = null;
        Selection = new HashSet<ObjectId>();
        Path = path;
        Sheet = Session.Schematic.FindSheet(id);
        Refresh();
    }

    [ObservableProperty]
    public partial IReadOnlySet<ObjectId> Selection { get; set; } = new HashSet<ObjectId>();

    /// <summary>The canvas tool; null is the select tool.</summary>
    [ObservableProperty]
    public partial SchematicTool? Tool { get; set; }

    /// <summary>What the project runs on.</summary>
    internal ISimulatorBackend Simulator => KnownSimulators.Of(Session.Project.PreferredSimulator);

    /// <summary>The live checks of the current document (Problems pane), with its connectivity.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemMarks))]
    public partial CheckResult? Checks { get; private set; }

    /// <summary>What the simulator (and the netlist made for it) said in the last run; cleared by the next run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemMarks))]
    public partial IReadOnlyList<Diagnostic> RunDiagnostics { get; set; } = [];

    /// <summary>What was not carried over when the project was imported, or last exported for another program; empty for other projects.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Diagnostic> ImportReport { get; set; } = [];

    /// <summary>The objects to badge on the canvas, each with its errors and warnings.</summary>
    public IReadOnlyDictionary<ObjectId, ProblemMark> ProblemMarks =>
        (Checks?.Diagnostics ?? []).Concat(RunDiagnostics)
            .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .OrderByDescending(d => d.IsError)
            .SelectMany(d => d.Objects.Select(id => (Id: id, Diagnostic: d)))
            .GroupBy(p => p.Id, p => p.Diagnostic)
            .ToDictionary(g => g.Key, g => new ProblemMark(g.Any(d => d.IsError), [.. g.Select(d => d.Message).Distinct()]));

    /// <summary>The objects of the net the selected wire or label is on, drawn highlighted; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Highlight))]
    public partial IReadOnlySet<ObjectId> HighlightedNet { get; private set; } = new HashSet<ObjectId>();

    /// <summary>What the trace under the pointer in the results is about: its net, or its part; null for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Highlight))]
    public partial IReadOnlySet<ObjectId>? TraceHighlight { get; set; }

    /// <summary>What the canvas draws highlighted: a hovered trace's net or part, else the selected net.</summary>
    public IReadOnlySet<ObjectId> Highlight => TraceHighlight ?? HighlightedNet;

    /// <summary>The names of the nets and parts in results, and which of them are digital.</summary>
    public SchematicSignals Signals => field ??= new SchematicSignals(this);

    /// <summary>Raised when the probe tool or Alt+click asks to plot what an object carries (cross-probing).</summary>
    public event EventHandler<ObjectId>? ProbeRequested;

    /// <summary>Plots the net's voltage or digital signal, or the part's current, of <paramref name="id"/>, if there are results to plot from.</summary>
    public void Probe(ObjectId id) => ProbeRequested?.Invoke(this, id);

    /// <summary>The name of the highlighted net, for the status line; null for none.</summary>
    [ObservableProperty]
    public partial string? NetName { get; private set; }

    /// <summary>Raised to scroll the canvas to objects (a click in the Problems pane).</summary>
    public event EventHandler<IReadOnlyList<ObjectId>>? RevealRequested;

    /// <summary>Selects <paramref name="ids"/> and scrolls the canvas to them.</summary>
    public void Reveal(IReadOnlyList<ObjectId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Select(id => Session.Schematic.FindSheetOfParameter(id) ?? Session.Schematic.FindSheetOfCoupling(id)).FirstOrDefault(s => s is not null) is { } owner)
        {
            // The Inspector lists the sheet's parameters when nothing is selected.
            ShowSheet(owner.Id);
            Selection = new HashSet<ObjectId>();
            RequestInspect();
            return;
        }

        if (Sheet is not null && !ids.Any(Sheet.Objects.ContainsKey) &&
            ids.Select(Session.Schematic.FindSheetOf).FirstOrDefault(s => s is not null) is { } other)
        {
            ShowSheet(other.Id);
        }

        var sheet = Sheet;
        var present = sheet is null ? [] : ids.Where(sheet.Objects.ContainsKey).ToList();
        if (present.Count == 0)
        {
            return;
        }

        Selection = present.ToHashSet();
        RevealRequested?.Invoke(this, present);
    }

    /// <summary>The last edit that could not be made, for the status line; null when the last edit worked.</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>Shows why something could not be done in the status line.</summary>
    public void ShowError(string message) => Error = message;

    /// <summary>Takes down the last error once what it was about worked.</summary>
    public void ClearError() => Error = null;

    public bool CanUndo => Session.UndoLabel is not null;

    public bool CanRedo => Session.RedoLabel is not null;

    /// <summary>Applies an edit from the canvas. A rejected edit leaves the document as it was and sets <see cref="Error"/>.</summary>
    public void Apply(SchematicEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        DefinitionMove? moved = null;
        Apply(() =>
        {
            // Parameters and models typed as a directive are not kept as text on the sheet.
            if (edit is AddObjects { Objects: [Directive directive] } && MoveDefinitions.HasDefinitions(directive.Text))
            {
                var move = new MoveDefinitions([directive.Id], Replace: true);
                moved = move.Move(edit.Apply(Session.Schematic));
                return new SchematicChange(moved.IsEmpty ? edit : new CompositeEdit(edit.Label, [edit, move]));
            }

            return new SchematicChange(edit);
        });
        if (Error is null && moved is { IsEmpty: false })
        {
            DefinitionsMoved?.Invoke(this, moved);
        }
    }

    /// <summary>Raised when a directive that was placed had parameters or models, which went where they belong instead.</summary>
    public event EventHandler<DefinitionMove>? DefinitionsMoved;

    /// <summary>
    /// Applies an edit that may give nets or parts other names, and changes the names in measurements, plots and wherever else
    /// they are used, as one undo step.
    /// </summary>
    public void ApplyRename(SchematicEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        Apply(() => NameChange.For(edit, Session.Schematic, Library, Simulator.Dialect));
    }

    private void Apply(Func<ProjectEdit> edit)
    {
        try
        {
            Session.Execute(edit());
            Error = null;
        }
        catch (EditException e)
        {
            Error = e.Message;
        }
    }

    /// <summary>Raised when a part is double-clicked; the window shows the Inspector.</summary>
    public event EventHandler? InspectRequested;

    public void RequestInspect() => InspectRequested?.Invoke(this, EventArgs.Empty);

    public void Undo() => ShowChange(() => Session.Undo());

    public void Redo() => ShowChange(() => Session.Redo());

    /// <summary>Undoing something on another sheet shows that sheet, so that it does not go unnoticed.</summary>
    private void ShowChange(Action change)
    {
        var before = Session.Schematic;
        change();
        var changed = Session.Schematic.Sheets.Where(s => before.FindSheet(s.Id) is { } old && !ReferenceEquals(old, s)).ToList();
        if (changed.Count > 0 && changed.TrueForAll(s => s.Id != Sheet?.Id))
        {
            ShowSheet(changed[0].Id);
        }
    }

    /// <summary>Starts placing <paramref name="part"/>; it follows the pointer until Esc.</summary>
    public void StartPlacing(PartInfo part)
    {
        ArgumentNullException.ThrowIfNull(part);
        var reference = new ComponentRef(part.Source, part.Name);
        var prefix = Catalog.Find(reference.ToString()) is { } definition ? definition.SpicePrefix : "X";
        _lastPlacement = new PlaceTool(reference, prefix, part.Name, sheet => Melange.Netlist.RfPorts.ValuesOfNew(reference, sheet.Components));
        Tool = _lastPlacement;
    }

    /// <summary>Raised when a field elsewhere asks for a click on the schematic; the window brings it into view.</summary>
    public event EventHandler? PickingStarted;

    /// <summary>Uses a tool that waits for one click on the schematic; the selection stays.</summary>
    public void StartPicking(PickTool tool)
    {
        // Leaving the select tool drops the selection, which picking is not about.
        var selection = Selection;
        Tool = tool ?? throw new ArgumentNullException(nameof(tool));
        Selection = selection;
        PickingStarted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A part of Melange's own library.</summary>
    public static ComponentRef BasicPart(string name) => new(Melange.Library.Basic.BasicLibrary.SourceId, name);

    /// <summary>Places the last placed part again (Insert); false when nothing was placed yet.</summary>
    public bool RepeatPlacement()
    {
        if (_lastPlacement is null)
        {
            return false;
        }

        _lastPlacement = new PlaceTool(_lastPlacement.Part, _lastPlacement.Prefix, _lastPlacement.Title, _lastPlacement.ValuesOfNew);
        Tool = _lastPlacement;
        return true;
    }

    /// <summary>Raised after <see cref="LibraryChanged"/>, so the canvas redraws parts whose symbol arrived or went.</summary>
    public event EventHandler? LibraryUpdated;

    /// <summary>A library was added or finished scanning: parts may have gained definitions or symbols. Runs the checks again.</summary>
    public void LibraryChanged()
    {
        Catalog = new BlockCatalog(Library, Session.Schematic);
        Refresh();
        LibraryUpdated?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectionChanged(IReadOnlySet<ObjectId> value) => UpdateHighlight();

    private void UpdateHighlight()
    {
        var selected = Selection.Count == 1 && Sheet?.Find(Selection.First()) is Wire or NetLabel or Port or BusTap ? Selection.First() : default;
        if (Checks?.Connectivity.BusOf(selected) is { } bus)
        {
            HighlightedNet = bus.Nets.SelectMany(n => n.Objects).ToHashSet();
            NetName = bus.Title;
            return;
        }

        var net = selected.IsEmpty ? null : Checks?.NetOf(selected);
        HighlightedNet = net is null ? new HashSet<ObjectId>() : net.Objects.ToHashSet();
        NetName = net?.Name;
    }

    /// <summary>Whether the blocks of a path still exist and lead to <paramref name="sheet"/>.</summary>
    private static bool LeadsTo(SchematicDocument document, SheetHierarchy hierarchy, BlockPath path, ObjectId sheet)
    {
        if (path.IsRoot)
        {
            return !hierarchy.IsBlock(sheet);
        }

        ObjectId? on = null;
        foreach (var block in path.Blocks)
        {
            var parent = document.FindSheetOf(block);
            if (parent is null || (on is { } expected ? parent.Id != expected : hierarchy.IsBlock(parent.Id)))
            {
                return false;
            }

            on = ((ComponentInstance)parent.Objects[block]).Definition.SheetId;
        }

        return on == sheet;
    }

    private static bool SameSheetsExcept(SchematicDocument a, SchematicDocument b, ObjectId? except) =>
        a.Sheets.Where(s => s.Id != except).SequenceEqual(b.Sheets.Where(s => s.Id != except), ReferenceEqualityComparer.Instance);

    private void Refresh()
    {
        var document = Session.Schematic;
        var hierarchy = SheetHierarchy.Of(document);
        var sheet = Sheet is { } shown ? document.FindSheet(shown.Id) : null;
        sheet ??= hierarchy.TopSheets.FirstOrDefault() ?? document.Sheets.FirstOrDefault();
        if (sheet is not null && !LeadsTo(document, hierarchy, Path, sheet.Id))
        {
            Path = hierarchy.PathTo(sheet.Id) ?? BlockPath.Root;
        }

        // The canvas indexes everything again when the catalog changes, so keep it while only the sheet it shows was
        // edited: that one is never a block on itself.
        if (Catalog is null || !ReferenceEquals(Catalog.Document.Parts, document.Parts) || !ReferenceEquals(Catalog.Document.Code, document.Code) || !SameSheetsExcept(Catalog.Document, document, sheet?.Id))
        {
            Catalog = new BlockCatalog(Library, document);
        }

        Models = document.Models;
        Parts = document.Parts;
        Code = document.Code;
        Sheet = sheet;
        PathText = Path.IsRoot ? "" : string.Join(" / ", Path.Blocks
            .Select(b => (document.FindSheetOf(b)?.Find(b) as ComponentInstance)?.Designator ?? "?")
            .Prepend(document.FindSheetOf(Path.Blocks[0])?.Name ?? "?"));
        var tabs = document.Sheets.Select(s => new SheetTab(s.Id, s.Name, s.Id == sheet?.Id, sheet is not null && !SheetHierarchy.WouldRecurse(document, s.Id, sheet.Id))).ToList();
        if (!tabs.SequenceEqual(Sheets))
        {
            Sheets = tabs;
        }

        Checks = DesignChecks.Run(document, Library, reference => Catalog.FindSymbol(reference) is not null, Simulator.Dialect);
        OnPropertyChanged(nameof(Simulator));
        UpdateHighlight();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(ProjectName));
        OnPropertyChanged(nameof(DocumentTitle));
    }
}
