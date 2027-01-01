using Melange.Analysis;
using Melange.Core.Units;

namespace Melange.App.ViewModels;

/// <summary>A value the optimizer may change: which, between what limits, and what it can be bought as.</summary>
public sealed class OptimizationVariableFormViewModel : FormViewModel
{
    private static readonly string[] Series = ["Any value", "E6", "E12", "E24", "E96"];

    public OptimizationVariableFormViewModel(OptimizationVariable variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        SetFields(
        [
            new FieldViewModel("name", "Part or parameter", FieldKind.Text, variable.Name, hint: "A part such as R1, or a .param name") { Signal = SignalUse.Adjustable },
            new FieldViewModel("values", "Choose from", FieldKind.Choice, Series[(int)variable.Values], choices: Series, hint: "The standard values parts are made in: E12 has 12 per decade"),
            new FieldViewModel("min", "Smallest", FieldKind.Number, Format(variable.Min), optional: true, hint: "Value ÷ 10"),
            new FieldViewModel("max", "Largest", FieldKind.Number, Format(variable.Max), optional: true, hint: "Value × 10"),
        ]);
    }

    /// <summary>The fields across the card, and the limits side by side under them.</summary>
    public IEnumerable<FieldViewModel> Wide => Fields.Take(2);

    public FieldViewModel Smallest => Field("min")!;

    public FieldViewModel Largest => Field("max")!;

    public OptimizationVariable? Build() => IsValid
        ? new OptimizationVariable(Text("name"), Optional("min"), Optional("max"), (PreferredValues)Array.IndexOf(Series, Text("values")))
        : null;
}

/// <summary>A goal of the optimizer: what is looked at, and its target.</summary>
public sealed class OptimizationGoalFormViewModel : FormViewModel
{
    private static readonly string[] Quantities = ["Measurement", "Upper cutoff", "Lower cutoff", "Gain at", "Peak gain", "Unity gain", "Phase margin", "Gain margin"];
    private static readonly string[] Comparisons = ["Equal to", "At most", "At least"];

    private readonly string _signal;
    private GoalQuantity _quantity;

    /// <param name="goal">The goal.</param>
    /// <param name="signal">The signal a goal for the response starts with.</param>
    public OptimizationGoalFormViewModel(OptimizationGoal goal, string signal = "V(out)")
    {
        ArgumentNullException.ThrowIfNull(goal);
        _signal = signal;
        Remember(goal.Quantity == GoalQuantity.Measurement ? "measurement" : "of", goal.Of);
        Remember("at", Format(goal.At ?? 1e3));
        Remember("comparison", Comparisons[(int)goal.Comparison]);
        Remember("target", Format(goal.Target));
        Remember("within", Format(goal.Within));
        Reshape(Quantities[(int)goal.Quantity]);
    }

    /// <summary>A new goal that suits a profile: a cutoff for a frequency response, a measurement for the others.</summary>
    public static OptimizationGoal Default(SimulationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Analysis is Ac
            ? new OptimizationGoal(GoalQuantity.UpperCutoff, "V(out)", GoalComparison.Equal, 10e3)
            : profile.Analysis is SParameters ? new OptimizationGoal(GoalQuantity.UpperCutoff, "S21", GoalComparison.Equal, 100e6)
            : new OptimizationGoal(GoalQuantity.Measurement, profile.Measurements.FirstOrDefault()?.Name ?? "m1", GoalComparison.Equal, 1);
    }

    public OptimizationGoal? Build()
    {
        if (!IsValid)
        {
            return null;
        }

        var quantity = QuantityOf(Text("quantity"));
        return new OptimizationGoal(quantity, Text(quantity == GoalQuantity.Measurement ? "measurement" : "of"), (GoalComparison)Array.IndexOf(Comparisons, Text("comparison")), Number("target"))
        {
            At = Optional("at"),
            Within = Optional("within") ?? 1,
        };
    }

    private static GoalQuantity QuantityOf(string text) => (GoalQuantity)Array.IndexOf(Quantities, text);

    private protected override void Changed(FieldViewModel field)
    {
        if (field.Key == "quantity")
        {
            // A target in another unit means nothing for the new quantity.
            var quantity = QuantityOf(field.Text);
            var sameUnit = quantity != GoalQuantity.Measurement && _quantity != GoalQuantity.Measurement && UnitOf(quantity) == UnitOf(_quantity) && TargetLabel(quantity) == TargetLabel(_quantity);
            Reshape(field.Text, sameUnit ? null : quantity switch
            {
                GoalQuantity.UpperCutoff or GoalQuantity.LowerCutoff or GoalQuantity.UnityGain => "10k",
                GoalQuantity.PhaseMargin => "60",
                GoalQuantity.GainMargin => "10",
                GoalQuantity.Measurement => "1",
                _ => "0",
            });
        }
        else if (field.Key == "comparison")
        {
            Reshape(Text("quantity"));
        }

        base.Changed(field);
    }

    /// <summary>The label of the target, with its unit.</summary>
    private static string TargetLabel(GoalQuantity quantity) =>
        OptimizationGoal.IsDecibels(quantity) ? "Target (dB)" : quantity == GoalQuantity.PhaseMargin ? "Target (°)" : "Target";

    private static Unit? UnitOf(GoalQuantity quantity) => OptimizationGoal.IsFrequency(quantity) ? Unit.Hertz : null;

    private void Reshape(string text, string? target = null)
    {
        foreach (var shown in Fields)
        {
            Remember(shown.Key, shown.Text);
        }

        var quantity = _quantity = QuantityOf(text);
        var comparison = TextOf("comparison");
        SetFields(
        [
            new FieldViewModel("quantity", "Goal for", FieldKind.Choice, text, choices: Quantities),
            quantity == GoalQuantity.Measurement
                ? new FieldViewModel("measurement", "Measurement", FieldKind.Text, TextOf("measurement", "m1"), hint: "The name of one on the Measure tab") { Signal = SignalUse.Measurement }
                : new FieldViewModel("of", "Signal", FieldKind.Text, TextOf("of", _signal), hint: _signal == "S21" ? "Such as S21 for the gain, or S11 for the reflection" : "Such as V(out), or V(out)/V(in)") { Signal = SignalUse.Signal },
            .. quantity == GoalQuantity.GainAt ? [new FieldViewModel("at", "Frequency", FieldKind.Number, TextOf("at"), Unit.Hertz)] : Array.Empty<FieldViewModel>(),
            new FieldViewModel("comparison", "Should be", FieldKind.Choice, comparison, choices: Comparisons),
            new FieldViewModel("target", TargetLabel(quantity), FieldKind.Number, target ?? TextOf("target"), UnitOf(quantity)),
            .. comparison == Comparisons[0] ? [new FieldViewModel("within", "Off by at most (%)", FieldKind.Number, TextOf("within", "1"), hint: OptimizationGoal.IsDecibels(quantity) ? "1 % is about 0.1 dB" : "How close is close enough")] : Array.Empty<FieldViewModel>(),
        ]);
    }
}
