using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Application.Models;
using Melange.Core.Units;
using Melange.Library;

namespace Melange.App.ViewModels;

/// <summary>A symbol that can be chosen for a part.</summary>
/// <param name="Title">What it is called.</param>
/// <param name="Shape">The shape; null for the one that fits the pins.</param>
/// <param name="IsKept">The symbol that the part came with.</param>
public sealed record PartShapeChoice(string Title, PartShape? Shape, bool IsKept = false)
{
    public override string ToString() => Title;
}

/// <summary>A pin of the part in the editor: where it is, and what the symbol calls it.</summary>
public sealed partial class PartPinRow : ObservableObject
{
    private readonly Action<PartPinRow> _changed;
    private readonly Action<PartPinRow, int> _move;
    private bool _isShowing;

    public PartPinRow(PlacedPin pin, Action<PartPinRow> changed, Action<PartPinRow, int> move)
    {
        _changed = changed;
        _move = move;
        Pin = pin;
        Name = "";
        Show(pin, null, true, true);
    }

    public static IReadOnlyList<string> Sides { get; } = ["Left", "Right", "Top", "Bottom"];

    public PlacedPin Pin { get; private set; }

    public string Node => Pin.Node;

    /// <summary>Whether the symbol can call it something else than the text does.</summary>
    public bool HasName { get; init; } = true;

    [ObservableProperty]
    public partial string Name { get; set; }

    /// <summary>The side of the box, as an index of <see cref="Sides"/>.</summary>
    [ObservableProperty]
    public partial int SideIndex { get; set; }

    /// <summary>What its place in the shape is for, such as <c>Gate</c>; null in a box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlace))]
    public partial string? Place { get; private set; }

    public bool HasPlace => Place is not null;

    /// <summary>Whether it can be at another side.</summary>
    [ObservableProperty]
    public partial bool HasSide { get; private set; }

    /// <summary>False for a symbol that is kept as it is.</summary>
    [ObservableProperty]
    public partial bool CanEdit { get; private set; }

    public void Show(PlacedPin pin, string? place, bool isBox, bool canEdit)
    {
        _isShowing = true;
        Pin = pin;
        Name = pin.Name;
        SideIndex = (int)pin.Side;
        Place = place;
        HasSide = isBox;
        CanEdit = canEdit;
        _isShowing = false;
    }

    [RelayCommand]
    private void MoveUp() => _move(this, -1);

    [RelayCommand]
    private void MoveDown() => _move(this, 1);

    partial void OnNameChanged(string value) => Change(Pin with { Name = value ?? "" });

    partial void OnSideIndexChanged(int value)
    {
        if (value >= 0)
        {
            Change(Pin with { Side = (PinSide)value });
        }
    }

    private void Change(PlacedPin pin)
    {
        if (!_isShowing && pin != Pin)
        {
            Pin = pin;
            _changed(this);
        }
    }
}

/// <summary>A parameter of the part in the editor. Name and default are those of the text.</summary>
public sealed partial class PartParameterRow : ObservableObject
{
    private static readonly Unit?[] Units = [null, Unit.Ohm, Unit.Farad, Unit.Henry, Unit.Volt, Unit.Ampere, Unit.Second, Unit.Hertz];

    private readonly Action<PartParameterRow> _changed;
    private bool _isShowing;

    public PartParameterRow(ParameterDefinition parameter, bool canEdit, Action<PartParameterRow> changed)
    {
        _changed = changed;
        Name = parameter.Name;
        Default = "";
        Description = "";
        Show(parameter, canEdit);
    }

    public static IReadOnlyList<string> UnitNames { get; } = [.. Units.Select(u => u?.Symbol ?? "No unit")];

    public string Name { get; }

    [ObservableProperty]
    public partial string Default { get; private set; }

    [ObservableProperty]
    public partial int UnitIndex { get; set; }

    [ObservableProperty]
    public partial string Description { get; set; }

    /// <summary>Whether unit and description are for the user to say.</summary>
    [ObservableProperty]
    public partial bool CanEdit { get; private set; }

    public ParameterNote Note => new(Units[Math.Max(0, UnitIndex)], Description ?? "");

    public void Show(ParameterDefinition parameter, bool canEdit)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        _isShowing = true;
        Default = parameter.Inherited ?? parameter.Default ?? "";
        UnitIndex = Array.IndexOf(Units, parameter.Unit);

        // The part has it without spaces at the ends, which are still being typed here.
        if (parameter.Description != Description?.Trim())
        {
            Description = parameter.Description;
        }

        CanEdit = canEdit;
        _isShowing = false;
    }

    partial void OnUnitIndexChanged(int value) => Change();

    partial void OnDescriptionChanged(string value) => Change();

    private void Change()
    {
        if (!_isShowing)
        {
            _changed(this);
        }
    }
}

/// <summary>A problem in the part editor.</summary>
public sealed class PartProblemRow(PartProblem problem, Action<PartProblem> show)
{
    public string Text { get; } = problem.Line > 0 ? $"Line {problem.Line}: {problem.Message}" : problem.Message;

    public bool IsError => problem.IsError;

    /// <summary>Puts the cursor where it is.</summary>
    public IRelayCommand ShowCommand { get; } = new RelayCommand(() => show(problem), () => problem.Line > 0);
}
