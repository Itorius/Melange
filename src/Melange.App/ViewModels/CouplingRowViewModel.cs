using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Core;
using Melange.Schematic;

namespace Melange.App.ViewModels;

/// <summary>
/// One coupling between inductors in the Inspector, or a new one whose other inductors are not typed yet. <see cref="Commit"/> makes
/// the change, one undo step.
/// </summary>
public sealed partial class CouplingRowViewModel : ObservableObject
{
    private static readonly char[] Separators = [',', ';', ' ', '\t'];

    private readonly InspectorViewModel _inspector;
    private string _shownInductors = "";

    /// <param name="inspector">Knows the sheet, and makes the changes.</param>
    /// <param name="coupling">The coupling; for a new one, with the inductors it has so far.</param>
    /// <param name="isNew">Whether the sheet does not have it yet.</param>
    public CouplingRowViewModel(InspectorViewModel inspector, InductorCoupling coupling, bool isNew)
    {
        _inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        Coupling = coupling ?? throw new ArgumentNullException(nameof(coupling));
        IsNew = isNew;
        Show(coupling);
        if (isNew)
        {
            Inductors += ", ";
        }
    }

    /// <summary>What the sheet has, or what a new one starts from.</summary>
    public InductorCoupling Coupling { get; private set; }

    public bool IsNew { get; }

    public string Name => Coupling.Name;

    /// <summary>The designators, separated by commas.</summary>
    [ObservableProperty]
    public partial string Inductors { get; set; } = "";

    [ObservableProperty]
    public partial string Coefficient { get; set; } = "";

    /// <summary>The mutual inductance, or what is wrong.</summary>
    [ObservableProperty]
    public partial string Interpreted { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    /// <summary>Suggests inductors while typing.</summary>
    public Func<string, int, bool, Completion> CompleteInductors => _inspector.CompleteInductor;

    /// <summary>Suggests parameters while typing the coefficient.</summary>
    public Func<string, int, bool, Completion> CompleteCoefficient => _inspector.CompleteValue;

    /// <summary>Fills in the fields from the sheet, unless they show it already.</summary>
    internal void Show(InductorCoupling coupling)
    {
        var names = string.Join(", ", coupling.Inductors.Select(_inspector.DesignatorOf));
        var isSame = !IsNew && coupling == Coupling && names == _shownInductors;
        Coupling = coupling;
        if (!isSame)
        {
            _shownInductors = names;
            Inductors = names;
            Coefficient = coupling.Coefficient;
            OnPropertyChanged(nameof(Name));
        }

        Interpret();
    }

    /// <summary>Applies what was typed, once it is a coupling the sheet can have.</summary>
    public void Commit()
    {
        var (typed, problem) = Typed();
        if (typed is not null && problem is null && (IsNew || typed != Coupling))
        {
            _inspector.ChangeCoupling(this, typed);
        }
    }

    [RelayCommand]
    private void Delete() => _inspector.ChangeCoupling(this, null);

    partial void OnInductorsChanged(string value) => Interpret();

    partial void OnCoefficientChanged(string value) => Interpret();

    private (InductorCoupling? Coupling, string? Problem) Typed()
    {
        var ids = ImmutableArray.CreateBuilder<ObjectId>();
        foreach (var name in (Inductors ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (_inspector.FindInductor(name) is not { } id)
            {
                return (null, $"There is no inductor {name} on this sheet.");
            }

            ids.Add(id);
        }

        var typed = Coupling with { Inductors = ids.ToImmutable(), Coefficient = (Coefficient ?? "").Trim() };
        return (typed, _inspector.CouplingProblem(typed));
    }

    /// <summary>Reads the fields again, after the inductors or parameters may have changed.</summary>
    internal void Interpret()
    {
        var (typed, problem) = Typed();
        if (IsNew && typed is { Inductors.Length: < 2 })
        {
            (Interpreted, HasError) = ("Type the inductors to couple, such as L1, L2.", false);
            return;
        }

        HasError = problem is not null;
        Interpreted = problem ?? _inspector.MutualInductance(typed!);
    }
}
