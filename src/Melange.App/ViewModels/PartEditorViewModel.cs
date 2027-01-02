using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.CodeBlocks;
using Melange.Library.Sources;
using Melange.Library.Symbols;
using Melange.Library.VerilogA;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulation;

namespace Melange.App.ViewModels;

/// <summary>
/// The part editor: the SPICE or Verilog-A text of a part, beside the symbol, pins and parameters that come of it. Saving puts the part into the
/// project, one undo step (docs/architecture/03-schematic-model.md, "Parts made in Melange").
/// </summary>
public sealed partial class PartEditorViewModel : ObservableObject
{
    /// <summary>Texts longer than this are read when the typing pauses: published transistor models have megabytes.</summary>
    private const int LongText = 40_000;

    private static readonly string[] Starters =
    [
        """
        * A low-pass filter. The names after that of the .subckt are its pins,
        * and those with a value are parameters that each part can set.
        .subckt LowPass IN OUT COM R=1k C=100n
        R1 IN OUT {R}
        C1 OUT COM {C}
        .ends LowPass
        """,
        """
        * A diode. Transistors are NPN, PNP, NMOS, PMOS, VDMOS, NJF and PJF.
        .model MyDiode D(IS=2n N=1.8 RS=0.5 CJO=4p TT=10n BV=100)
        """,
        """
        `include "disciplines.vams"

        (* desc="Resistor with a voltage coefficient" *)
        module VaResistor(p, n);
          inout p, n;
          electrical p, n;
          (* desc="Resistance", units="Ohm", type="instance" *) parameter real r = 1000 from (0:inf);
          (* desc="Voltage coefficient", units="1/V", type="instance" *) parameter real vc = 0 from [0:inf);

          analog I(p, n) <+ V(p, n) / (r * (1 + vc * abs(V(p, n))));
        endmodule
        """,
        CodeBlock.Template("Counter"),
        CodeBlock.VerilogTemplate("Counter"),
    ];

    private readonly SchematicEditorViewModel _editor;
    private readonly string[] _texts = [.. Starters];
    private PartDraft _draft = PartDraft.Spice("");
    private PartBuild _build = new(null, []);
    private IReadOnlyDictionary<string, string> _others = ImmutableDictionary<string, string>.Empty;
    private ImmutableArray<PartProblem> _compiled = [];
    private ComponentRef? _reference;
    private ComponentDefinition? _original;
    private SymbolDefinition? _kept;
    private CancellationTokenSource? _checking;
    private DispatcherTimer? _typing;
    private bool _nameFollows;
    private bool _isShowing;

    // Whether the Verilog-A source is the user's own, or they agreed to run it. One that came with a project needs their yes, also after a change.
    private bool _isOwn;

    public PartEditorViewModel(SchematicEditorViewModel editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        editor.PropertyChanged += (_, e) =>
        {
            // The part would go into another project.
            if (e.PropertyName == nameof(SchematicEditorViewModel.Session))
            {
                Close();
            }
            else if (e.PropertyName == nameof(SchematicEditorViewModel.Code))
            {
                FollowCode();
            }
        };
    }

    public static IReadOnlyList<string> Kinds { get; } = ["SPICE subcircuit", "SPICE device model", "Verilog-A module", "C++ code block", "Verilog code block"];

    /// <summary>Asks whether changes may be lost.</summary>
    public Func<Task<bool>>? ConfirmDiscard { get; set; }

    /// <summary>Whether the user has agreed to run a model.</summary>
    public Func<VerilogAModel, bool>? IsTrusted { get; set; }

    /// <summary>Told which model the user wrote, so that they are not asked about it.</summary>
    public Action<VerilogAModel>? Trust { get; set; }

    /// <summary>Asks whether a model that came with the project may be compiled.</summary>
    public Func<VerilogAModel, Task<bool>>? Agree { get; set; }

    public Func<VerilogAModel, CancellationToken, Task<CompilerBuild>>? Compile { get; set; }

    /// <summary>Raised with the part that was saved.</summary>
    public event EventHandler<PartInfo>? Saved;

    /// <summary>Raised to put the cursor on a line of the text, from 1.</summary>
    public event EventHandler<int>? LineRequested;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    /// <summary>False for an imported part, which sheets find by the name of its file.</summary>
    [ObservableProperty]
    public partial bool CanRename { get; private set; }

    [ObservableProperty]
    public partial string Description { get; set; } = "";

    /// <summary>What the part is called without a description.</summary>
    [ObservableProperty]
    public partial string Kind { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenOutside))]
    [NotifyCanExecuteChangedFor(nameof(OpenOutsideCommand))]
    public partial bool IsNew { get; private set; }

    /// <summary>What a new part is written in, as an index of <see cref="Kinds"/>.</summary>
    [ObservableProperty]
    public partial int KindIndex { get; set; }

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompiler))]
    public partial bool IsVerilogA { get; private set; }

    /// <summary>The files of a Verilog-A model that has several.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFiles))]
    public partial IReadOnlyList<string> FileNames { get; private set; } = [];

    public bool HasFiles => FileNames.Count > 1;

    [ObservableProperty]
    public partial int FileIndex { get; set; }

    /// <summary>What can be the part, when the text has several.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMembers))]
    public partial IReadOnlyList<string> Members { get; private set; } = [];

    public bool HasMembers => Members.Count > 1;

    [ObservableProperty]
    public partial string? Member { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<PartShapeChoice> Shapes { get; private set; } = [];

    [ObservableProperty]
    public partial PartShapeChoice? Shape { get; set; }

    public ObservableCollection<PartPinRow> Pins { get; } = [];

    public ObservableCollection<PartParameterRow> Parameters { get; } = [];

    public bool HasParameters => Parameters.Count > 0;

    /// <summary>A sheet with just the part, as it was when the text was last right.</summary>
    [ObservableProperty]
    public partial Sheet? Preview { get; private set; }

    [ObservableProperty]
    public partial ISymbolCatalog? PreviewCatalog { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<PartProblemRow> Problems { get; private set; } = [];

    /// <summary>What the compiler said, when that was good, or that it is at work.</summary>
    [ObservableProperty]
    public partial string? CheckText { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(CheckCommand))]
    public partial bool CanSave { get; private set; }

    /// <summary>Whether something would be lost by closing.</summary>
    public bool IsChanged { get; private set; }

    /// <summary>Opens the editor for a part that does not exist yet.</summary>
    [RelayCommand]
    public void New()
    {
        Starters.CopyTo(_texts, 0);
        _isOwn = true;
        _nameFollows = true;
        OpenNew();
    }

    private void OpenNew()
    {
        if (KindIndex is CodeKind or VerilogKind)
        {
            OpenCode([new CodeFile("", _texts[KindIndex])], null);
            return;
        }

        Open(KindIndex == 2 ? PartDraft.VerilogA(_texts[2]) : PartDraft.Spice(_texts[KindIndex]), null, null);
    }

    /// <summary>Opens the editor for a part; gives the reason when that can't be.</summary>
    public string? Edit(ComponentRef reference)
    {
        _nameFollows = false;
        if (reference.IsCode)
        {
            return EditCode(reference);
        }

        var name = reference.ToString();
        if (_editor.Catalog.Find(name) is not { } definition)
        {
            return "Its model file is not in the model libraries of this computer.";
        }

        if (!PartDraft.CanEdit(definition))
        {
            return "Only parts with a readable SPICE or Verilog-A text can be edited, and this one has none.";
        }

        _isOwn = definition.VerilogA is not { IsFromProject: true } model || IsTrusted?.Invoke(model) == true;
        Open(PartDraft.Of(definition, _editor.Catalog.FindSymbol(name)), reference, definition);
        return null;
    }

    private void Open(PartDraft draft, ComponentRef? reference, ComponentDefinition? original)
    {
        Close();
        IsCode = false;
        _draft = draft;
        _reference = reference;
        _original = original;
        _kept = draft.Symbol;
        _compiled = [];
        _others = ProjectParts.ModelNames(_editor.Session.Schematic, reference);
        IsNew = reference is null;
        CanRename = reference is not { } known || ProjectParts.IsOwn(known);
        Title = reference is { } edited ? $"Edit {edited.Name[(edited.Name.LastIndexOf('/') + 1)..]}" : "New part";
        _isShowing = true;
        Name = reference?.Name ?? "";
        Description = draft.Description;
        IsVerilogA = draft.Language == PartLanguage.VerilogA;
        FileNames = [.. draft.Files.Select(f => f.Name)];
        FileIndex = 0;
        Text = draft.Files[0].Text;
        CheckText = null;
        _isShowing = false;
        Pins.Clear();
        Parameters.Clear();
        Preview = null;
        IsChanged = false;
        Refresh();
        IsOpen = true;
    }

    private void Close()
    {
        _checking?.Cancel();
        _typing?.Stop();
        IsOpen = false;
    }

    /// <summary>Closes without saving, after asking when something would be lost.</summary>
    [RelayCommand]
    private async Task CancelAsync()
    {
        if (!IsChanged || ConfirmDiscard is not { } confirm || await confirm().ConfigureAwait(true))
        {
            Close();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        FinishTyping();
        if (CanSave && IsCode)
        {
            await SaveCodeAsync().ConfigureAwait(true);
            return;
        }

        if (!CanSave || _build.Part is not { } part)
        {
            return;
        }

        var reference = ComponentRef.Parse(part.Reference);
        var old = _reference is { } before && _editor.Parts.Exists(p => p.Is(before)) ? before : (ComponentRef?)null;
        _editor.Apply(new SavePart(new ProjectPart(reference, PartFile.Write(part.Reference, part.Definition, part.Symbol)), old));
        if (_editor.Error is { } error)
        {
            Show([new PartProblem(error, true)]);
            return;
        }

        if (_isOwn && part.Definition.VerilogA is { } model)
        {
            Trust?.Invoke(model);
        }

        Close();
        Saved?.Invoke(this, new PartInfo(reference.Source, reference.Name, part.Definition.Description, ProjectParts.Category));
    }

    /// <summary>Compiles the Verilog-A source, to find the mistakes that only a compiler does.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task CheckAsync()
    {
        FinishTyping();
        if (IsCode)
        {
            await CheckAsync(CompileCodeAsync).ConfigureAwait(true);
            return;
        }

        if (Compile is not { } compile || _build.Part?.Definition.VerilogA is not { } model)
        {
            return;
        }

        if (!_isOwn)
        {
            if (Agree is not { } agree || !await agree(model).ConfigureAwait(true))
            {
                return;
            }

            _isOwn = true;
        }

        await CheckAsync(async token =>
        {
            CheckText = "Compiling…";
            return (true, await compile(model, token).ConfigureAwait(true));
        }).ConfigureAwait(true);
    }

    private async Task CheckAsync(Func<CancellationToken, Task<(bool, CompilerBuild?)>> compile)
    {
        _checking?.Cancel();
        using var checking = _checking = new CancellationTokenSource();
        try
        {
            if (await compile(checking.Token).ConfigureAwait(true) is (true, { } result) && _checking == checking && !checking.IsCancellationRequested)
            {
                CheckText = result.Errors.Count == 0 ? "It compiles without errors." : null;
                _compiled = [.. result.Errors.Select(e => new PartProblem(e.File is { } file && HasFiles ? $"{file}: {e.Message}" : e.Message, false, e.File, e.Line))];
                ShowProblems();
            }
        }
        catch (OperationCanceledException)
        {
            // The text changed, or the editor closed.
        }
        finally
        {
            if (_checking == checking)
            {
                _checking = null;
            }
        }
    }

    partial void OnKindIndexChanged(int value)
    {
        if (!_isShowing && IsOpen && IsNew && value >= 0)
        {
            var (wasChanged, description) = (IsChanged, Description);
            _typing?.Stop();
            OpenNew();
            if (!IsCode)
            {
                Description = description;
            }

            IsChanged = wasChanged;
        }
    }

    partial void OnNameChanged(string value)
    {
        if (!_isShowing)
        {
            _nameFollows = false;
            Change(_draft);
        }
    }

    partial void OnDescriptionChanged(string value) => Change(_draft with { Description = value ?? "" });

    partial void OnMemberChanged(string? value)
    {
        if (value is not null)
        {
            Change(_draft with { Member = value, Shape = null, Pins = [], Symbol = null });
        }
    }

    partial void OnFileIndexChanged(int value)
    {
        if (!_isShowing && value >= 0 && value < FileNames.Count)
        {
            _isShowing = true;
            Text = IsCode ? _code[value].Text : _draft.Files[value].Text;
            _isShowing = false;
        }
    }

    partial void OnTextChanged(string value)
    {
        if (_isShowing || FileIndex < 0)
        {
            return;
        }

        // What the compiler found is about another text now.
        _checking?.Cancel();
        _compiled = [];
        CheckText = null;
        IsChanged = true;
        if (IsCode)
        {
            _code = _code.SetItem(FileIndex, _code[FileIndex] with { Text = value ?? "" });
            if (IsNew)
            {
                _texts[KindIndex] = value ?? "";
            }

            RefreshCode();
            return;
        }

        _draft = _draft with { Files = _draft.Files.SetItem(FileIndex, _draft.Files[FileIndex] with { Text = value ?? "" }) };
        if (IsNew)
        {
            _texts[KindIndex] = value ?? "";
        }

        if (_draft.Files.Sum(f => (long)f.Text.Length) <= LongText)
        {
            Refresh();
            return;
        }

        if (_typing is null)
        {
            _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _typing.Tick += (_, _) => FinishTyping();
        }

        _typing.Stop();
        _typing.Start();
    }

    private void FinishTyping()
    {
        if (_typing?.IsEnabled == true)
        {
            _typing.Stop();
            Refresh();
        }
    }

    partial void OnShapeChanged(PartShapeChoice? value)
    {
        if (value is not null)
        {
            Change(_draft with { Symbol = value.IsKept ? _kept : null, Shape = value.Shape, Pins = value.Shape is null ? [] : _build.Pins });
        }
    }

    private void Change(PartDraft draft)
    {
        if (!_isShowing)
        {
            _draft = draft;
            IsChanged = true;
            Refresh();
        }
    }

    // From the first change, the pins stay where the user has them.
    private void PlacePins(IEnumerable<PlacedPin> pins) => Change(_draft with { Shape = _build.Shape ?? PartShape.Box, Pins = [.. pins] });

    private void MovePin(PartPinRow row, int by)
    {
        // Along its side of a box, past the pins of the other sides.
        var at = Pins.IndexOf(row);
        var to = at + by;
        while (row.HasSide && to >= 0 && to < Pins.Count && Pins[to].SideIndex != row.SideIndex)
        {
            to += by;
        }

        if (to >= 0 && to < Pins.Count)
        {
            var pins = Pins.Select(p => p.Pin).ToList();
            if (row.HasSide)
            {
                (pins[at], pins[to]) = (pins[to], pins[at]);
            }
            else
            {
                // The places stay, and the pins change places.
                (pins[at], pins[to]) = (pins[to] with { Side = pins[at].Side }, pins[at] with { Side = pins[to].Side });
            }

            PlacePins(pins);
        }
    }

    /// <summary>Makes the part anew and shows it. With a mistake in the text, the symbol and the lists stay as they were.</summary>
    private void Refresh()
    {
        if (IsCode)
        {
            RefreshCode();
            return;
        }

        var name = Name.Trim();
        _build = _draft.Build(_reference is { } known && !CanRename ? known : new ComponentRef(PartDraft.SourceId, IsName(name) ? name : "part"), _others);
        if (_nameFollows && _build.Member is { } member && member != name)
        {
            _isShowing = true;
            Name = name = member.Replace('/', '-');
            _isShowing = false;
            _build = _draft.Build(new ComponentRef(PartDraft.SourceId, name), _others);
        }

        _isShowing = true;
        Kind = _build.Kind;
        if (!_build.Members.SequenceEqual(Members))
        {
            Members = _build.Members;
        }

        Member = _build.Member;
        ShowShapes();
        if (_build.Nodes.Length > 0)
        {
            ShowPins();
        }

        if (_build.Part is { } part)
        {
            ShowParameters(part.Definition);
            var reference = ComponentRef.Parse(part.Reference);
            PreviewCatalog = new BlockCatalog(_editor.Library, SchematicDocument.Empty with { Parts = [new ProjectPart(reference, PartFile.Write(part.Reference, part.Definition, part.Symbol))] });
            Preview = new Sheet(ObjectId.NewId(), "Preview").With(new ComponentInstance(ObjectId.NewId(), reference, part.Definition.SpicePrefix + "1", GridPoint.Origin));
        }

        _isShowing = false;
        Show(_build.Problems);
    }

    private void ShowProblems()
    {
        if (IsCode)
        {
            ShowCode();
        }
        else
        {
            Show(_build.Problems);
        }
    }

    private static bool IsName(string name) => name.Length > 0 && !name.Contains('/', StringComparison.Ordinal) && !name.Any(char.IsControl);

    private void Show(ImmutableArray<PartProblem> problems)
    {
        var all = problems.ToList();
        var name = Name.Trim();
        if (CanRename && !IsName(name) && _build.Member is not null)
        {
            all.Insert(0, new PartProblem(name.Length == 0 ? "The part needs a name." : "The name of a part can't have a slash.", true));
        }
        else if (CanRename && _editor.Parts.Exists(p => p.Is(new ComponentRef(PartDraft.SourceId, IsName(name) ? name : "part")) && !(_reference is { } own && p.Is(own))))
        {
            all.Insert(0, new PartProblem($"The project already has a part {name}.", true));
        }

        if (_reference is { } reference && _original is { } before && _build.Part?.Definition is { } now
            && !before.Pins.Select(p => p.Position).SequenceEqual(now.Pins.Select(p => p.Position)) && ProjectParts.CountOf(_editor.Session.Schematic, reference) is > 0 and var count)
        {
            all.Add(new PartProblem($"{(count == 1 ? "1 of these is" : $"{count} of these are")} on the sheets. The pins are at other places now, so look at the wires there.", false));
        }

        CanSave = _build.Part is not null && !all.Exists(p => p.IsError);
        Problems = [.. all.Concat(_compiled).Select(p => new PartProblemRow(p, GoTo))];
    }

    private void GoTo(PartProblem problem)
    {
        FileIndex = problem.File is { } file ? Math.Max(0, FileNames.ToList().IndexOf(file)) : 0;

        LineRequested?.Invoke(this, problem.Line);
    }

    private void ShowShapes()
    {
        if (_build.Nodes.Length == 0)
        {
            return;
        }

        var choices = new List<PartShapeChoice> { new("Automatic", null) };
        if (_kept is { } kept && kept.Pins.Length == _build.Nodes.Length)
        {
            choices.Add(new("As it came", null, true));
        }

        choices.AddRange(PartDraft.ShapesFor(_build.Nodes.Length).Select(s => new PartShapeChoice(TitleOf(s), s)));
        if (!choices.SequenceEqual(Shapes))
        {
            Shapes = choices;
        }

        Shape = _build.Shape is null ? Shapes.First(s => s.IsKept) : Shapes.First(s => !s.IsKept && s.Shape == (_draft.Shape is null ? null : _build.Shape));
    }

    private static string TitleOf(PartShape shape) => shape switch
    {
        PartShape.Box => "Box with named pins",
        PartShape.OpAmp => "Op amp",
        PartShape.Npn => "NPN transistor",
        PartShape.Pnp => "PNP transistor",
        PartShape.Nmos => "N-channel MOSFET",
        PartShape.Pmos => "P-channel MOSFET",
        PartShape.Voltage => "Voltage source",
        PartShape.Current => "Current source",
        _ => shape.ToString(),
    };

    private void ShowPins()
    {
        // The rows stay while their pins do, so that typing in one is not interrupted.
        if (!Pins.Select(p => p.Node).SequenceEqual(_build.Pins.Select(p => p.Node)))
        {
            Pins.Clear();
            foreach (var pin in _build.Pins)
            {
                Pins.Add(new PartPinRow(pin, _ => PlacePins(Pins.Select(p => p.Pin)), MovePin));
            }
        }

        var places = _build.Shape is { } shape ? PartDraft.PlacesOf(shape) : [];
        for (var i = 0; i < Pins.Count; i++)
        {
            Pins[i].Show(_build.Pins[i], i < places.Length ? places[i] : null, _build.Shape == PartShape.Box, _build.Shape is not null);
        }
    }

    private void ShowParameters(ComponentDefinition definition)
    {
        if (!Parameters.Select(p => p.Name).SequenceEqual(definition.Parameters.Select(p => p.Name)))
        {
            Parameters.Clear();
            foreach (var parameter in definition.Parameters)
            {
                Parameters.Add(new PartParameterRow(parameter, _build.TakesNotes, r => Change(_draft with { Notes = _draft.Notes.SetItem(r.Name, r.Note) })));
            }

            OnPropertyChanged(nameof(HasParameters));
        }

        for (var i = 0; i < Parameters.Count; i++)
        {
            Parameters[i].Show(definition.Parameters[i], _build.TakesNotes);
        }
    }
}
