using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Application;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.ViewModels;

/// <summary>
/// The schematic document: the sheet shown in the editor, its selection and tool, and the edits the canvas asks
/// for, applied through a <see cref="DocumentSession"/> so each one is an undo step. Until projects open and save
/// (#72) it edits a new, untitled project.
/// </summary>
public sealed partial class SchematicEditorViewModel : ObservableObject
{
    private PlaceTool? _lastPlacement;

    public SchematicEditorViewModel(LibraryCatalog library, DocumentSession? session = null)
    {
        Library = library ?? throw new ArgumentNullException(nameof(library));
        Session = session ?? NewSession();
        Session.Changed += (_, _) => Refresh();
        Refresh();
    }

    public DocumentSession Session { get; }

    public LibraryCatalog Library { get; }

    /// <summary>The sheet in the editor: the document's first sheet.</summary>
    [ObservableProperty]
    public partial Sheet? Sheet { get; private set; }

    [ObservableProperty]
    public partial IReadOnlySet<ObjectId> Selection { get; set; } = new HashSet<ObjectId>();

    /// <summary>The canvas tool; null is the select tool.</summary>
    [ObservableProperty]
    public partial SchematicTool? Tool { get; set; }

    /// <summary>The live checks of the current document (Problems pane), with its connectivity.</summary>
    [ObservableProperty]
    public partial CheckResult? Checks { get; private set; }

    /// <summary>The objects of the net the selected wire or label is on, drawn highlighted; empty for none.</summary>
    [ObservableProperty]
    public partial IReadOnlySet<ObjectId> HighlightedNet { get; private set; } = new HashSet<ObjectId>();

    /// <summary>The name of the highlighted net, for the status line; null for none.</summary>
    [ObservableProperty]
    public partial string? NetName { get; private set; }

    /// <summary>Raised to scroll the canvas to objects (a click in the Problems pane).</summary>
    public event EventHandler<IReadOnlyList<ObjectId>>? RevealRequested;

    /// <summary>Selects <paramref name="ids"/> and scrolls the canvas to them.</summary>
    public void Reveal(IReadOnlyList<ObjectId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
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

    public bool CanUndo => Session.UndoLabel is not null;

    public bool CanRedo => Session.RedoLabel is not null;

    /// <summary>Applies an edit from the canvas. A rejected edit leaves the document as it was and sets <see cref="Error"/>.</summary>
    public void Apply(SchematicEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        try
        {
            Session.Execute(edit);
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

    public void Undo() => Session.Undo();

    public void Redo() => Session.Redo();

    /// <summary>Starts placing <paramref name="part"/>; it follows the pointer until Esc.</summary>
    public void StartPlacing(PartInfo part)
    {
        ArgumentNullException.ThrowIfNull(part);
        var reference = new ComponentRef(part.Source, part.Name);
        var prefix = Library.Find(reference.ToString()) is { } definition ? definition.SpicePrefix : "X";
        _lastPlacement = new PlaceTool(reference, prefix, part.Name);
        Tool = _lastPlacement;
    }

    /// <summary>Places the last placed part again (Insert); false when nothing was placed yet.</summary>
    public bool RepeatPlacement()
    {
        if (_lastPlacement is null)
        {
            return false;
        }

        _lastPlacement = new PlaceTool(_lastPlacement.Part, _lastPlacement.Prefix, _lastPlacement.Title);
        Tool = _lastPlacement;
        return true;
    }

    /// <summary>Raised after <see cref="LibraryChanged"/>, so the canvas redraws parts whose symbol arrived or went.</summary>
    public event EventHandler? LibraryUpdated;

    /// <summary>A library was added or finished scanning: parts may have gained definitions or symbols. Runs the checks again.</summary>
    public void LibraryChanged()
    {
        Refresh();
        LibraryUpdated?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectionChanged(IReadOnlySet<ObjectId> value) => UpdateHighlight();

    private void UpdateHighlight()
    {
        var net = Selection.Count == 1 && Sheet?.Find(Selection.First()) is Wire or NetLabel or Port ? Checks?.NetOf(Selection.First()) : null;
        HighlightedNet = net is null ? new HashSet<ObjectId>() : net.Objects.ToHashSet();
        NetName = net?.Name;
    }

    private void Refresh()
    {
        Sheet = Session.Schematic.Sheets.FirstOrDefault();
        Checks = DesignChecks.Run(Session.Schematic, Library, reference => Library.FindSymbol(reference) is not null);
        UpdateHighlight();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private static DocumentSession NewSession()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Main");
        return DocumentSession.New(new Project("Untitled") { Schematic = SchematicDocument.Empty.AddSheet(sheet) });
    }
}
