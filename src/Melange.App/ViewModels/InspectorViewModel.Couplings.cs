using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Core;
using Melange.Core.Units;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.ViewModels;

/// <summary>
/// The couplings between inductors: those of the selected inductor, those between several selected ones, or all of the sheet when nothing is
/// selected.
/// </summary>
public sealed partial class InspectorViewModel
{
    /// <summary>The most inductors of one coupling whose mutual inductances are written out; four have six of them.</summary>
    private const int MostWrittenOut = 3;

    private IReadOnlyList<ObjectId> _coupled = [];
    private ObjectId? _coupledSheet;

    public ObservableCollection<CouplingRowViewModel> Couplings { get; } = [];

    /// <summary>Whether couplings have a place in what is shown.</summary>
    [ObservableProperty]
    public partial bool HasCouplings { get; private set; }

    /// <summary>Whether several inductors are selected, maybe with other things.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    public partial bool HasSeveralInductors { get; private set; }

    /// <summary>Whether there is an inductor to couple the selected one with, or the selected ones are not coupled yet.</summary>
    [ObservableProperty]
    public partial bool CanCouple { get; private set; }

    /// <summary>What the couplings are about when there are none, or how to read them.</summary>
    [ObservableProperty]
    public partial string CouplingHint { get; private set; } = "";

    /// <summary>Couples the selected inductors, or the selected one with the only other; with more to choose from, it adds a row to type them in.</summary>
    [RelayCommand]
    private void AddCoupling()
    {
        if (_editor.Sheet is not { } sheet || !CanCouple || Couplings is [.., { IsNew: true }])
        {
            return;
        }

        var inductors = _coupled;
        if (inductors is [var only] && Partners(sheet, only) is [var partner])
        {
            inductors = [only, partner];
        }

        var coupling = new InductorCoupling(ObjectId.NewId(), SetCoupling.NextName(_editor.Session.Schematic), [.. inductors], "1");
        if (inductors.Count > 1)
        {
            _editor.Apply(new SetCoupling(sheet.Id, coupling.Id, coupling));
        }
        else
        {
            Couplings.Add(new CouplingRowViewModel(this, coupling, isNew: true));
        }
    }

    internal void ChangeCoupling(CouplingRowViewModel row, InductorCoupling? coupling)
    {
        if (row.IsNew)
        {
            Couplings.Remove(row);
            if (coupling is null)
            {
                return;
            }
        }

        if (_editor.Sheet is { } sheet)
        {
            _editor.Apply(new SetCoupling(sheet.Id, row.Coupling.Id, coupling));
        }
    }

    /// <summary>The inductors of the sheet that are not coupled to one yet.</summary>
    private List<ObjectId> Partners(Sheet sheet, ObjectId inductor)
    {
        var coupled = sheet.Couplings.Where(c => c.Inductors.Contains(inductor)).SelectMany(c => c.Inductors).Append(inductor).ToHashSet();
        return [.. sheet.Components.Where(c => !coupled.Contains(c.Id) && IsInductor(c)).Select(c => c.Id)];
    }

    private bool IsInductor(ComponentInstance component) => CouplingChecks.IsInductor(component, _editor.Catalog);

    /// <summary>Follows the sheet and the selection, and keeps the rows that stay, so that the keyboard stays in the field it is in.</summary>
    private void ShowCouplings(Sheet? sheet, IReadOnlyList<ObjectId> selected)
    {
        List<ObjectId> inductors = [.. selected.Where(id => sheet!.Objects[id] is ComponentInstance part && IsInductor(part))];
        if (sheet?.Id != _coupledSheet || !inductors.ToHashSet().SetEquals(_coupled))
        {
            Couplings.Clear();
        }

        (_coupledSheet, _coupled) = (sheet?.Id, inductors);
        var isShown = selected.Count == 0 || (selected.Count == 1 ? inductors.Count == 1 : inductors.Count > 1);
        var shown = sheet is null || !isShown ? []
            : sheet.Couplings.Where(c => inductors.Count == 0 || c.Inductors.Intersect(inductors).Count() >= Math.Min(inductors.Count, 2)).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            if (i == Couplings.Count || Couplings[i].IsNew)
            {
                Couplings.Insert(i, new CouplingRowViewModel(this, shown[i], isNew: false));
            }
            else
            {
                Couplings[i].Show(shown[i]);
            }
        }

        while (Couplings.Count > shown.Count && !Couplings[shown.Count].IsNew)
        {
            Couplings.RemoveAt(shown.Count);
        }

        foreach (var row in Couplings.Skip(shown.Count))
        {
            row.Interpret();
        }

        CanCouple = isShown && sheet is not null && inductors.Count switch
        {
            0 => false,
            1 => Partners(sheet, inductors[0]).Count > 0,
            _ => shown.Count == 0,
        };
        CouplingHint = shown.Count > 0 ? "1 is ideal coupling, 0 none. The dot on the schematic marks the first pin of each inductor; a negative coefficient turns the coupling around."
            : CanCouple ? "Not coupled. Coupled inductors make a transformer."
            : "To make a transformer, place another inductor on this sheet and couple them.";
        HasSeveralInductors = selected.Count > 1 && inductors.Count > 1;
        HasCouplings = isShown && (inductors.Count > 0 || shown.Count > 0);
    }

    internal string DesignatorOf(ObjectId id) => (_editor.Sheet?.Find(id) as ComponentInstance)?.Designator ?? "?";

    internal ObjectId? FindInductor(string name) =>
        _editor.Sheet?.Components.FirstOrDefault(c => string.Equals(c.Designator, name, StringComparison.OrdinalIgnoreCase) && IsInductor(c))?.Id;

    internal string? CouplingProblem(InductorCoupling coupling) => _editor.Sheet is { } sheet ? SetCoupling.Problem(sheet, coupling) : null;

    internal Completion CompleteInductor(string text, int caret, bool all) =>
        Completion.Of(text, caret, [.. (_editor.Sheet?.Components ?? []).Where(IsInductor).Select(c => c.Designator).Order(NaturalComparer.Instance)], [], all);

    /// <summary>The mutual inductance of every two of the inductors, as <c>M = 500 µH</c>; empty when only the simulation knows it.</summary>
    internal string MutualInductance(InductorCoupling coupling)
    {
        if (coupling.Inductors.Length > MostWrittenOut || Number(coupling.Coefficient) is not { } k)
        {
            return "";
        }

        var parts = coupling.Inductors.Select(id => _editor.Sheet?.Find(id)).OfType<ComponentInstance>()
            .Select(c => (c.Designator, Value: Number(c.Properties.GetValueOrDefault("value")))).ToList();
        var pairs = parts.SelectMany((a, i) => parts.Skip(i + 1).Select(b => (a, b)))
            .Where(p => p.a.Value * p.b.Value >= 0)
            .Select(p => (Of: $"{p.a.Designator}, {p.b.Designator}", M: EngineeringNotation.FormatRounded(k * Math.Sqrt(p.a.Value!.Value * p.b.Value!.Value), Unit.Henry)))
            .ToList();
        return pairs is [var one] && parts.Count == 2 ? $"M = {one.M}" : string.Join("\n", pairs.Select(p => $"M({p.Of}) = {p.M}"));
    }

    private double? Number(string? value) =>
        !EngineeringNotation.TryParse(value, out var number, out _) ? null : number.IsExpression ? Evaluate(number.Expression!) : number.Number;
}
