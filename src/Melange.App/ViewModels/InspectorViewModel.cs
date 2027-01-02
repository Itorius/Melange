using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Units;
using Melange.Library;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.ViewModels;

/// <summary>
/// One parameter in the Inspector. <see cref="Text"/> is what is typed; <see cref="Interpreted"/> says how Melange
/// reads it while typing (<c>1M</c> is 1 MΩ, <c>1m</c> is 1 mΩ). <see cref="Commit"/> makes the change, one undo step.
/// </summary>
public sealed partial class ParameterRowViewModel : ObservableObject
{
    private readonly Action<string, string?> _commit;
    private readonly Action<ParameterRowViewModel>? _editWaveform;
    private readonly Func<string, double?>? _evaluate;
    private string _committed;

    public ParameterRowViewModel(ParameterDefinition parameter, string? value, IReadOnlyList<string> modelChoices, Action<string, string?> commit, Action<ParameterRowViewModel>? editWaveform = null,
        Func<string, double?>? evaluate = null, Func<string, int, bool, Completion>? complete = null)
    {
        _evaluate = evaluate;
        Complete = parameter.Kind is ParameterKind.Number or ParameterKind.SourceValue ? complete : null;
        Parameter = parameter;
        _commit = commit;
        _editWaveform = editWaveform;
        _committed = value ?? "";
        ModelChoices = modelChoices;
        Text = _committed;
    }

    public ParameterDefinition Parameter { get; }

    public string Name => Parameter.Name;

    public string Label => (Parameter.DisplayName ?? Parameter.Name) + (Parameter.Unit is { } unit ? $" ({unit.Symbol})" : "");

    public string Description => Parameter.Description ?? "";

    /// <summary>The heading above the row, for the first one of a group; null for none.</summary>
    public string? Heading { get; init; }

    /// <summary>Models to pick from, for a <c>model</c> parameter; empty otherwise.</summary>
    public IReadOnlyList<string> ModelChoices { get; }

    public bool IsModel => string.Equals(Parameter.Name, "model", StringComparison.OrdinalIgnoreCase);

    public bool IsPlain => !IsModel;

    /// <summary>Whether the value can be edited as a waveform: it is what a source puts out.</summary>
    public bool IsWaveform => _editWaveform is not null && Parameter.Kind == ParameterKind.SourceValue;

    /// <summary>Suggests parameters while typing; null for a value that is no number.</summary>
    public Func<string, int, bool, Completion>? Complete { get; }

    /// <summary>Opens the text of the model, or a new one; null when the part's kind of model is not known.</summary>
    public IRelayCommand? EditModelCommand { get; init; }

    public bool CanEditModel => EditModelCommand is not null;

    /// <summary>Opens the waveform editor on the value.</summary>
    [RelayCommand]
    private void EditWaveform() => _editWaveform?.Invoke(this);

    [ObservableProperty]
    public partial string Text { get; set; }

    [ObservableProperty]
    public partial string Interpreted { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    /// <summary>Applies the typed text if it changed; empty text clears the value (the default applies).</summary>
    public void Commit()
    {
        var text = (Text ?? "").Trim();
        if (text == _committed)
        {
            return;
        }

        _committed = text;
        _commit(Parameter.Name, text.Length == 0 ? null : text);
    }

    partial void OnTextChanged(string value) => Interpret();

    /// <summary>Reads the value again, after the parameters it uses may have changed.</summary>
    internal void Interpret() => (Interpreted, HasError) = Interpret(Parameter, Text, _evaluate);

    /// <summary>How a typed value reads, and whether it is invalid.</summary>
    /// <param name="parameter">What the value is for.</param>
    /// <param name="text">The value.</param>
    /// <param name="evaluate">Gives the value of an expression of parameters, or null when it has none before the simulation.</param>
    public static (string Text, bool Error) Interpret(ParameterDefinition parameter, string? text, Func<string, double?>? evaluate = null)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        var value = (text ?? "").Trim();
        if (value.Length == 0)
        {
            return ((parameter.Default ?? parameter.Inherited) is { } d ? $"Default: {d}" : parameter.Required ? "Required" : "", parameter.Required && parameter.Default is null);
        }

        switch (parameter.Kind)
        {
            case ParameterKind.Number when parameter.IsEquation(value):
                return ("Equation", false);
            case ParameterKind.Number:
            case ParameterKind.SourceValue when !value.Contains('(', StringComparison.Ordinal):
                if (!EngineeringNotation.TryParse(value, ScaleRules.Melange, out var number, out var diagnostic))
                {
                    return (diagnostic?.Message ?? "Not a number", true);
                }

                if (number.IsExpression)
                {
                    return (evaluate?.Invoke(number.Expression!) is { } worked ? $"= {EngineeringNotation.FormatRounded(worked, parameter.Unit)}" : "Expression", false);
                }

                var shown = $"= {EngineeringNotation.FormatDisplay(number.Number, parameter.Unit)}";
                return diagnostic is null ? (shown, false) : ($"{shown}. {diagnostic.Message}", true);
            case ParameterKind.SourceValue:
                return ("Waveform", false);
            default:
                return ("", false);
        }
    }
}

/// <summary>
/// The Inspector pane, driven by the editor's selection: one part shows its designator and parameters, with a model
/// picker for semiconductors; a port or net label shows its name and settings; several objects show how many there are.
/// With nothing selected it shows the parameters of the sheet. Inductors have their couplings too.
/// </summary>
public sealed partial class InspectorViewModel : ObservableObject
{
    /// <summary>The <c>.model</c> type each basic semiconductor takes.</summary>
    private static readonly Dictionary<string, string> ModelTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["melange-basic:diode"] = "D",
        ["melange-basic:npn"] = "NPN",
        ["melange-basic:pnp"] = "PNP",
        ["melange-basic:nmos"] = "NMOS",
        ["melange-basic:pmos"] = "PMOS",
    };

    private readonly SchematicEditorViewModel _editor;
    private ComponentInstance? _shown;
    private ComponentDefinition? _shownDefinition;
    private ImmutableList<ProjectModel>? _shownModels;
    private ObjectId? _shownSheet;

    /// <param name="editor">The editor whose selection is shown.</param>
    /// <param name="libraryModels">Model names for a device type from installed libraries (LTspice's), if any.</param>
    public InspectorViewModel(SchematicEditorViewModel editor, Func<string, IReadOnlyList<string>>? libraryModels = null)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        LibraryModels = libraryModels;
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SchematicEditorViewModel.Selection) or nameof(SchematicEditorViewModel.Sheet) or nameof(SchematicEditorViewModel.Models))
            {
                Refresh();
            }
        };
        Refresh();
    }

    /// <summary>Model names for a device type from installed libraries, such as LTspice's standard models.</summary>
    public Func<string, IReadOnlyList<string>>? LibraryModels { get; set; }

    /// <summary>The waveform editor, which the value of a source opens.</summary>
    public WaveformViewModel Waveform { get; } = new();

    [ObservableProperty]
    public partial ComponentInstance? Component { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    [ObservableProperty]
    public partial string Summary { get; private set; } = "";

    [ObservableProperty]
    public partial string Designator { get; set; } = "";

    public bool HasComponent => Component is not null;

    /// <summary>The selected port, when only that is selected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPort), nameof(HasNothing), nameof(HasSummary))]
    public partial Port? Port { get; private set; }

    public bool HasPort => Port is not null;

    /// <summary>The selected net label, when only that is selected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLabel), nameof(HasNothing), nameof(HasSummary))]
    public partial NetLabel? Label { get; private set; }

    public bool HasLabel => Label is not null;

    /// <summary>The selected bus tap, when only that is selected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTap), nameof(HasNothing), nameof(HasSummary))]
    public partial BusTap? Tap { get; private set; }

    public bool HasTap => Tap is not null;

    /// <summary>The nets the tap takes, as typed.</summary>
    [ObservableProperty]
    public partial string TapNets { get; set; } = "";

    /// <summary>Changes the nets of the tap; empty leaves it to the label of its wire.</summary>
    public void CommitTapNets()
    {
        if (Tap is { } tap && _editor.Sheet is { } sheet && TapNets.Trim() is var nets && nets != (tap.Nets ?? ""))
        {
            _editor.Apply(new SetBusTap(sheet.Id, tap.Id, nets.Length == 0 ? null : nets));
        }

        TapNets = Tap?.Nets ?? ""; // what it is now, also when it was refused
    }

    public bool HasNothing => !HasComponent && !HasPort && !HasLabel && !HasTap;

    /// <summary>Whether nothing is selected, so that the sheet itself is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    public partial bool HasSheet { get; private set; }

    public bool HasSummary => HasNothing && !HasSheet && !HasSeveralInductors;

    [ObservableProperty]
    public partial string SheetName { get; private set; } = "";

    /// <summary>The parameters of the sheet, and at the end a new one that is being typed.</summary>
    public ObservableCollection<SheetParameterRowViewModel> SheetParameters { get; } = [];

    /// <summary>Adds an empty row, which becomes a parameter once it has a name and a value.</summary>
    [RelayCommand]
    private void AddSheetParameter()
    {
        if (SheetParameters is not [.., { Parameter: null }])
        {
            SheetParameters.Add(NewRow(null));
        }
    }

    private SheetParameterRowViewModel NewRow(SheetParameter? parameter) =>
        new(parameter, ChangeSheetParameter, (text, of) => _editor.Parameters.Evaluate(text, of), (text, caret, all, of) =>
            Completion.OfParameters(text, caret, [.. _editor.Parameters.Names.Where(n => !n.Equals(of, StringComparison.OrdinalIgnoreCase))], all, isExpression: true));

    private double? Evaluate(string expression) => _editor.Parameters.Evaluate(expression);

    internal Completion CompleteValue(string text, int caret, bool all) => Completion.OfParameters(text, caret, _editor.Parameters.Names, all);

    private void ChangeSheetParameter(SheetParameterRowViewModel row, SheetParameter? parameter)
    {
        if (row.Parameter is null && parameter is null)
        {
            SheetParameters.Remove(row);
        }
        else if (_editor.Sheet is { } sheet)
        {
            _editor.Apply(new SetSheetParameter(sheet.Id, row.Parameter?.Name, parameter));
        }
    }

    /// <summary>Follows the sheet, and keeps the rows that stay, so that the keyboard stays in the field it is in.</summary>
    private void ShowSheet(Sheet? sheet)
    {
        SheetName = sheet?.Name ?? "";
        if (sheet?.Id != _shownSheet)
        {
            _shownSheet = sheet?.Id;
            SheetParameters.Clear();
        }

        var parameters = sheet?.Parameters ?? [];
        for (var i = 0; i < parameters.Count; i++)
        {
            if (i == SheetParameters.Count)
            {
                SheetParameters.Add(NewRow(parameters[i]));
            }
            else if (SheetParameters[i].Parameter != parameters[i])
            {
                SheetParameters[i].Show(parameters[i]);
            }
        }

        while (SheetParameters.Count > parameters.Count && SheetParameters[parameters.Count].Parameter is not null)
        {
            SheetParameters.RemoveAt(parameters.Count);
        }

        foreach (var row in SheetParameters)
        {
            row.Interpret();
        }
    }

    /// <summary>Whether the part is a block, whose sheet can be opened.</summary>
    public bool IsBlock => Component?.Definition.SheetId is not null;

    [ObservableProperty]
    public partial string PortName { get; set; } = "";

    /// <summary>The port's direction as an index: input, output, bidirectional.</summary>
    [ObservableProperty]
    public partial int PortDirectionIndex { get; set; }

    public static IReadOnlyList<string> PortDirections { get; } = ["Input", "Output", "Bidirectional"];

    [ObservableProperty]
    public partial string LabelName { get; set; } = "";

    /// <summary>How the name reads, as an index: horizontal, vertical.</summary>
    [ObservableProperty]
    public partial int LabelRotationIndex { get; set; }

    /// <summary>The point of the name on the wire, as an index of <see cref="LabelOrigins"/>.</summary>
    [ObservableProperty]
    public partial int LabelOriginIndex { get; set; }

    public static IReadOnlyList<string> LabelRotations { get; } = ["Horizontal", "Vertical"];

    /// <summary>In the order of <see cref="LabelOrigin"/>.</summary>
    public static IReadOnlyList<string> LabelOrigins { get; } =
        ["Bottom left", "Bottom center", "Bottom right", "Middle left", "Center", "Middle right", "Top left", "Top center", "Top right"];

    /// <summary>Renames the label when its name changed; one undo step.</summary>
    public void CommitLabelName()
    {
        if (Label is { } label && LabelName.Trim() is var name && name != label.Name && _editor.Sheet is { } sheet)
        {
            Rename(new RenameNet(sheet.Id, label.Id, name, RenamesOthers));
        }

        LabelName = Label?.Name ?? ""; // what it is now, also when the name was refused
    }

    /// <summary>Whether a new name goes to the <see cref="OthersText"/> too, so the net stays in one piece.</summary>
    [ObservableProperty]
    public partial bool RenamesOthers { get; set; } = true;

    /// <summary>
    /// Whether what refers to a net or part by its name gets the new one too: measurements, plots, expressions and so on.
    /// It is on again for the next one that is selected.
    /// </summary>
    [ObservableProperty]
    public partial bool UpdatesUses { get; set; } = true;

    private void Rename(SchematicEdit edit)
    {
        if (UpdatesUses)
        {
            _editor.ApplyRename(edit);
        }
        else
        {
            _editor.Apply(edit);
        }
    }

    /// <summary>The other labels and ports that are one net with the selected one by their name; null for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOthers))]
    public partial string? OthersText { get; private set; }

    public bool HasOthers => OthersText is not null;

    private void ShowOthers(SheetObject? named, bool isAnother)
    {
        if (isAnother)
        {
            RenamesOthers = true;
            UpdatesUses = true;
        }

        var count = named is null ? 0 : RenameNet.Namesakes(_editor.Session.Schematic, _editor.Sheet!.Id, named.Id).Length;
        var name = named is NetLabel label ? label.Name : (named as Port)?.Name;
        var isBus = BusName.TryParse(name, out var bus);
        OthersText = count switch
        {
            0 => null,
            1 when isBus => $"Also rename the other label of {bus.Base}",
            _ when isBus => $"Also rename the {count} other labels of {bus.Base}",
            1 => $"Also rename the other {name}",
            _ => $"Also rename the {count} others called {name}",
        };
    }

    partial void OnLabelRotationIndexChanged(int value)
    {
        if (value >= 0 && Label is { } label)
        {
            ApplyLabel(label with { Vertical = value == 1 });
        }
    }

    partial void OnLabelOriginIndexChanged(int value)
    {
        if (value >= 0 && Label is { } label)
        {
            ApplyLabel(label with { Origin = (LabelOrigin)value });
        }
    }

    private void ApplyLabel(NetLabel changed)
    {
        if (changed != Label && _editor.Sheet is { } sheet)
        {
            _editor.Apply(new SetLabel(sheet.Id, changed.Id, changed.Name, changed.Origin, changed.Vertical));
        }

        LabelName = Label?.Name ?? ""; // what it is now, also when the name was refused
    }

    private void ShowLabel(NetLabel? label)
    {
        Label = null; // so that filling in the fields is not taken for an edit
        LabelName = label?.Name ?? "";
        LabelRotationIndex = label?.Vertical == true ? 1 : 0;
        LabelOriginIndex = (int)(label?.Origin ?? default);
        Label = label;
    }

    /// <summary>Opens a part in the part editor.</summary>
    public Action<ComponentRef>? EditPart { get; set; }

    /// <summary>Whether the part is made of a text that the part editor can change.</summary>
    public bool CanEditPart => Component is not null && _shownDefinition is { } definition && (definition.Code is not null || PartDraft.CanEdit(definition));

    [RelayCommand]
    private void OpenPart()
    {
        if (Component is { } component)
        {
            EditPart?.Invoke(component.Definition);
        }
    }

    /// <summary>Shows the block's sheet in the editor.</summary>
    [RelayCommand]
    private void OpenBlock()
    {
        if (Component is { } component)
        {
            _editor.OpenBlock(component.Id);
        }
    }

    /// <summary>Renames the port, and with it its net, when its name changed; one undo step.</summary>
    public void CommitPortName()
    {
        if (Port is { } port && PortName.Trim() is var name && name != port.Name && _editor.Sheet is { } sheet)
        {
            Rename(new RenameNet(sheet.Id, port.Id, name, RenamesOthers));
        }

        ShowPort();
    }

    partial void OnPortDirectionIndexChanged(int value)
    {
        if (value >= 0 && Port is { } port)
        {
            ApplyPort((PortDirection)value);
        }
    }

    private void ApplyPort(PortDirection direction)
    {
        if (Port is { } port && _editor.Sheet is { } sheet && direction != port.Direction)
        {
            _editor.Apply(new SetPort(sheet.Id, port.Id, port.Name, direction));
        }

        ShowPort();
    }

    private void ShowPort()
    {
        PortName = Port?.Name ?? "";
        PortDirectionIndex = (int)(Port?.Direction ?? default);
    }

    public ObservableCollection<ParameterRowViewModel> Parameters { get; } = [];

    /// <summary>Renames the part, wherever it is used, when the designator changed; one undo step.</summary>
    public void CommitDesignator()
    {
        if (Component is { } component && _editor.Sheet is { } sheet && Designator.Trim() is { Length: > 0 } name && name != component.Designator)
        {
            Rename(new SetDesignator(sheet.Id, component.Id, name));
        }

        Designator = Component?.Designator ?? "";
    }

    /// <summary>The models a part of this definition can use: the project's own first, then <c>.model</c> directives on the sheet, then libraries.</summary>
    public IReadOnlyList<string> ModelsFor(ComponentRef definition)
    {
        // The type of a Verilog-A model is its module, which is no model by itself.
        var module = _editor.Catalog.Find(definition.ToString())?.VerilogA?.NetlistName;
        if ((module ?? ModelTypes.GetValueOrDefault(definition.ToString())) is not { } type)
        {
            return [];
        }

        var fromSheet = _editor.Sheet is { } sheet ? ModelDirectives(sheet, type) : [];
        var fromLibraries = module is null ? LibraryModels?.Invoke(type) ?? [] : [];
        var fromProject = _editor.Models.Where(m => m.Type.Equals(type, StringComparison.OrdinalIgnoreCase)).Select(m => m.Name);
        return [.. fromProject.Concat(fromSheet).Concat(module is null ? [type] : []).Concat(fromLibraries).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The editor for the project's models.</summary>
    public ProjectModelsViewModel? ModelEditor { get; set; }

    /// <summary>Opens the project's model that a part has, or else a new one for the part.</summary>
    private void EditModel(ObjectId id, ParameterDefinition parameter, string type)
    {
        var name = Parameters.FirstOrDefault(p => p.IsModel)?.Text?.Trim();
        if (_editor.Models.Find(m => !m.IsSubcircuit && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) is { } model)
        {
            ModelEditor?.Open(model);
        }
        else if (_editor.Sheet is { } sheet)
        {
            ModelEditor?.New($".model My{type} {type}()", m => new SetProperty(sheet.Id, id, parameter.Name, m.Name) { NameInText = parameter.NameInText });
        }
    }

    /// <summary>The type of the <c>.model</c> that a part takes; null when it takes none, or any.</summary>
    private string? ModelTypeOf(ComponentRef definition) => _editor.Catalog.Find(definition.ToString())?.VerilogA?.NetlistName ?? ModelTypes.GetValueOrDefault(definition.ToString());

    /// <summary>The names of <c>.model NAME TYPE</c> lines in the sheet's directives whose type is <paramref name="type"/>.</summary>
    public static IEnumerable<string> ModelDirectives(Sheet sheet, string type)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        foreach (var directive in sheet.Directives)
        {
            foreach (Match match in ModelLine().Matches(directive.Text))
            {
                if (string.Equals(match.Groups["type"].Value, type, StringComparison.OrdinalIgnoreCase))
                {
                    yield return match.Groups["name"].Value;
                }
            }
        }
    }

    [GeneratedRegex(@"^\s*\.model\s+(?<name>\S+)\s+(?<type>[A-Za-z_]\w*)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ModelLine();

    private void Refresh()
    {
        var sheet = _editor.Sheet;
        var selected = sheet is null ? [] : _editor.Selection.Where(sheet.Objects.ContainsKey).ToList();
        var component = selected.Count == 1 ? sheet!.Objects[selected[0]] as ComponentInstance : null;
        var port = selected.Count == 1 ? sheet!.Objects[selected[0]] as Port : null;
        ShowOthers(selected.Count == 1 ? sheet!.Objects[selected[0]] : null, selected is not [var only] || only != (Label?.Id ?? Port?.Id ?? Component?.Id));
        if (!Equals(port, Port))
        {
            Port = null; // so that filling in the fields is not taken for an edit
            PortDirectionIndex = (int)(port?.Direction ?? default);
            Port = port;
            ShowPort();
        }

        var label = selected.Count == 1 ? sheet!.Objects[selected[0]] as NetLabel : null;
        if (label != Label)
        {
            ShowLabel(label);
        }

        var tap = selected.Count == 1 ? sheet!.Objects[selected[0]] as BusTap : null;
        if (tap != Tap)
        {
            Tap = tap;
            TapNets = tap?.Nets ?? "";
        }

        ShowSheet(sheet);
        ShowCouplings(sheet, selected);
        HasSheet = sheet is not null && selected.Count == 0;
        Summary = selected.Count switch
        {
            0 => "Nothing selected",
            1 when port is not null || label is not null || tap is not null => "",
            1 when component is null => $"A {sheet!.Objects[selected[0]].Describe()} is selected",
            1 => "",
            _ => $"{selected.Count} items selected",
        };

        // A block's parameters come from its sheet, so they can change while the block does not.
        var definition = component is null ? null : _editor.Catalog.Find(component.Definition.ToString());
        if (ReferenceEquals(component, _shown) && (ReferenceEquals(definition, _shownDefinition) || !(IsBlock || CanEditPart)) && ReferenceEquals(_editor.Models, _shownModels))
        {
            foreach (var row in Parameters)
            {
                row.Interpret();
            }

            return;
        }

        _shown = component;
        _shownDefinition = definition;
        _shownModels = _editor.Models;
        Component = component;
        Parameters.Clear();
        if (component is null)
        {
            Title = "";
            Designator = "";
            NotifyComponent();
            return;
        }

        Title = definition?.Description ?? component.Definition.ToString();
        Designator = component.Designator;
        var models = ModelsFor(component.Definition);
        var modelType = ModelTypeOf(component.Definition);
        var parameters = (definition?.For(component.Properties) ?? definition)?.Parameters ?? [];
        if (definition?.WithPrefix is not null && component.Properties.ContainsKey(ComponentDefinition.PrefixProperty))
        {
            // Rare enough to show only for a part that has it.
            parameters = [new(ComponentDefinition.PrefixProperty, ParameterKind.Text, Default: definition.SpicePrefix, Description: "SPICE prefix of this part, instead of its symbol's") { DisplayName = "SPICE prefix" }, .. parameters];
        }

        foreach (var parameter in parameters)
        {
            component.Properties.TryGetValue(parameter.Name, out var value);
            var choices = string.Equals(parameter.Name, "model", StringComparison.OrdinalIgnoreCase) ? models : [];
            var isFirst = Parameters.Count == 0 || Parameters[^1].Parameter.Group != parameter.Group;
            Parameters.Add(new ParameterRowViewModel(parameter, value, choices, (name, text) => SetParameter(component.Id, name, text, parameter.NameInText), EditWaveform, Evaluate, CompleteValue)
            {
                Heading = isFirst ? parameter.Group : null,
                EditModelCommand = modelType is not null && parameter.Name.Equals("model", StringComparison.OrdinalIgnoreCase) ? new RelayCommand(() => EditModel(component.Id, parameter, modelType)) : null,
            });
        }

        NotifyComponent();
    }

    private void NotifyComponent()
    {
        OnPropertyChanged(nameof(HasComponent));
        OnPropertyChanged(nameof(HasNothing));
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(IsBlock));
        OnPropertyChanged(nameof(CanEditPart));
    }

    private void EditWaveform(ParameterRowViewModel row) =>
        Waveform.Open(Component?.Designator ?? "", row.Parameter, row.Text, text =>
        {
            row.Text = text;
            row.Commit();
        }, Evaluate, CompleteValue);

    private void SetParameter(ObjectId id, string name, string? value, string nameInText)
    {
        if (_editor.Sheet is { } sheet)
        {
            _editor.Apply(new SetProperty(sheet.Id, id, name, value) { NameInText = nameInText });
        }
    }
}
