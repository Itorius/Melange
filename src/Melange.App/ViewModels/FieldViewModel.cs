using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Core.Units;

namespace Melange.App.ViewModels;

/// <summary>What a <see cref="FieldViewModel"/> holds and how it is shown.</summary>
public enum FieldKind
{
    /// <summary>A number with an optional unit, typed in Melange's notation (<c>1M</c> is mega, <c>1m</c> milli).</summary>
    Number,

    /// <summary>A whole number.</summary>
    Integer,

    /// <summary>Free text without spaces, such as a signal name.</summary>
    Text,

    /// <summary>Free text that may hold spaces, such as a profile's name.</summary>
    Title,

    /// <summary>A list of numbers separated by commas or spaces.</summary>
    NumberList,

    /// <summary>Which crossing counts: a whole number from 1, or "last".</summary>
    Occurrence,

    /// <summary>One of <see cref="FieldViewModel.Choices"/>.</summary>
    Choice,

    /// <summary>On or off.</summary>
    Toggle,
}

/// <summary>
/// One field of a form in the Simulation pane. Typed fields say how the text reads while typing (as the Inspector
/// does) and change the profile when committed (Enter or leaving the field); choices and toggles change it at once.
/// </summary>
public sealed partial class FieldViewModel : ObservableObject
{
    private Action? _changed;
    private string _committed;

    public FieldViewModel(string key, string label, FieldKind kind, string text = "", Unit? unit = null, bool optional = false, IReadOnlyList<string>? choices = null, string? hint = null)
    {
        Key = key;
        Label = unit is null ? label : $"{label} ({unit.Symbol})";
        Kind = kind;
        Unit = unit;
        IsOptional = optional;
        Choices = choices ?? [];
        Hint = hint ?? "";
        _committed = text;
        Text = text;
        (Interpreted, HasError) = Interpret(Text);
        if (kind == FieldKind.Choice && !Choices.Contains(text))
        {
            Text = _committed = Choices.FirstOrDefault() ?? "";
        }
    }

    /// <summary>Names the field inside its form, so text survives when the form changes shape.</summary>
    public string Key { get; }

    public string Label { get; }

    public FieldKind Kind { get; }

    public Unit? Unit { get; }

    public bool IsOptional { get; }

    public IReadOnlyList<string> Choices { get; }

    /// <summary>Shown under an empty field, or as its tooltip.</summary>
    public string Hint { get; }

    public bool IsTyped => Kind is FieldKind.Number or FieldKind.Integer or FieldKind.Text or FieldKind.Title or FieldKind.NumberList or FieldKind.Occurrence;

    public bool IsChoice => Kind == FieldKind.Choice;

    public bool IsToggle => Kind == FieldKind.Toggle;

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    /// <summary>For a toggle: whether it is on (its text is "true").</summary>
    public bool IsChecked
    {
        get => Text == "true";
        set
        {
            if (value != IsChecked)
            {
                Text = value ? "true" : "false";
                Commit();
            }
        }
    }

    [ObservableProperty]
    public partial string Interpreted { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    /// <summary>Called when the field's committed value changes; set by the form that owns it.</summary>
    internal void OnChanged(Action changed) => _changed = changed;

    /// <summary>Takes the typed text if it changed and reads correctly.</summary>
    public void Commit()
    {
        var text = (Text ?? "").Trim();
        if (text == _committed || HasError)
        {
            return;
        }

        _committed = text;
        _changed?.Invoke();
    }

    /// <summary>Puts back the committed text (Esc).</summary>
    public void Revert() => Text = _committed;

    /// <summary>The number typed, or null when empty or not a number.</summary>
    public double? Number => Kind is FieldKind.Number or FieldKind.Integer && TryNumber(Text, out var n) ? n : null;

    /// <summary>The numbers typed in a list field.</summary>
    public IReadOnlyList<double> Numbers =>
        [.. Split(Text).Select(t => TryNumber(t, out var n) ? n : double.NaN)];

    partial void OnTextChanged(string value)
    {
        (Interpreted, HasError) = Interpret(value);
        OnPropertyChanged(nameof(IsChecked));
        if (!IsTyped && value != _committed)
        {
            Commit();
        }
    }

    private (string, bool) Interpret(string? text)
    {
        var value = (text ?? "").Trim();
        if (!IsTyped)
        {
            return ("", false);
        }

        if (value.Length == 0)
        {
            // An empty optional field shows its hint as the placeholder, so the note under it would repeat it.
            return IsOptional ? (Hint.Length > 0 ? "" : "Simulator chooses", false) : ("Required", true);
        }

        switch (Kind)
        {
            case FieldKind.Number:
                if (!EngineeringNotation.TryParse(value, ScaleRules.Melange, out var number, out var diagnostic) || number.IsExpression)
                {
                    return (diagnostic?.Message ?? "Not a number", true);
                }

                var shown = $"= {EngineeringNotation.FormatDisplay(number.Number, Unit)}";
                return diagnostic is null ? (shown, false) : ($"{shown}. {diagnostic.Message}", true);
            case FieldKind.Integer:
                return TryNumber(value, out var whole) && whole == Math.Floor(whole) && whole is >= 1 and <= int.MaxValue
                    ? ("", false)
                    : ("A whole number, 1 or more", true);
            case FieldKind.Occurrence:
                return value.Equals("last", StringComparison.OrdinalIgnoreCase)
                    || int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1
                    ? ("", false)
                    : ("1 or more, or last", true);
            case FieldKind.NumberList:
                var items = Split(value);
                var bad = items.FirstOrDefault(t => !TryNumber(t, out _));
                return bad is null ? ($"{items.Count} value{(items.Count == 1 ? "" : "s")}", false) : ($"'{bad}' is not a number", true);
            case FieldKind.Title:
                return ("", false);
            default:
                return value.Any(char.IsWhiteSpace) ? ("No spaces", true) : ("", false);
        }
    }

    private static List<string> Split(string? text) =>
        [.. (text ?? "").Split([',', ' ', ';', '\t'], StringSplitOptions.RemoveEmptyEntries)];

    private static bool TryNumber(string? text, out double number)
    {
        number = 0;
        if (!EngineeringNotation.TryParse(text, ScaleRules.Melange, out var value, out var diagnostic) || value.IsExpression || diagnostic is not null)
        {
            return false;
        }

        number = value.Number;
        return true;
    }

    /// <summary>A number for a field: compact SPICE-style text such as <c>10m</c>, in Melange's notation.</summary>
    public static string Format(double? value) => value is { } v ? EngineeringNotation.FormatSpice(v).Replace("meg", "M", StringComparison.OrdinalIgnoreCase) : "";
}
