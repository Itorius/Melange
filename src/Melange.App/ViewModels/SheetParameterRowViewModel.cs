using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Core.Units;
using Melange.Schematic;

namespace Melange.App.ViewModels;

/// <summary>
/// One parameter of the sheet in the Inspector, or a new one that has no name and value yet. <see cref="Commit"/> makes the
/// change, one undo step.
/// </summary>
public sealed partial class SheetParameterRowViewModel : ObservableObject
{
    private readonly Action<SheetParameterRowViewModel, SheetParameter?> _change;

    /// <param name="parameter">The parameter; null for a new one.</param>
    /// <param name="change">Makes the row's parameter what it is given; null deletes it.</param>
    public SheetParameterRowViewModel(SheetParameter? parameter, Action<SheetParameterRowViewModel, SheetParameter?> change)
    {
        _change = change;
        Show(parameter);
    }

    /// <summary>What the sheet has; null for a new one.</summary>
    public SheetParameter? Parameter { get; private set; }

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Value { get; set; } = "";

    [ObservableProperty]
    public partial string Comment { get; set; } = "";

    /// <summary>How the value reads, or what is wrong.</summary>
    [ObservableProperty]
    public partial string Interpreted { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    /// <summary>Fills in the fields from the sheet.</summary>
    internal void Show(SheetParameter? parameter)
    {
        Parameter = parameter;
        Name = parameter?.Name ?? "";
        Value = parameter?.Value ?? "";
        Comment = parameter?.Comment ?? "";
        Interpret();
    }

    /// <summary>Applies what was typed, once it is a parameter. A new one waits until it has a name and a value.</summary>
    public void Commit()
    {
        var typed = Typed();
        if (typed != Parameter && typed.Problem is null)
        {
            _change(this, typed);
        }
    }

    [RelayCommand]
    private void Delete() => _change(this, null);

    private SheetParameter Typed() =>
        new((Name ?? "").Trim(), (Value ?? "").Trim()) { Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim() };

    partial void OnNameChanged(string value) => Interpret();

    partial void OnValueChanged(string value) => Interpret();

    private void Interpret()
    {
        var typed = Typed();
        var isIncomplete = Parameter is null && (typed.Name.Length == 0 || typed.Value.Length == 0);
        HasError = !isIncomplete && typed.Problem is not null;
        Interpreted = isIncomplete ? "" : typed.Problem ?? (typed.Number is { } number ? $"= {EngineeringNotation.FormatDisplay(number, null)}" : "Expression");
    }
}
