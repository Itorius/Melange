using System.Globalization;
using Melange.Analysis;

namespace Melange.App.ViewModels;

/// <summary>The tolerance runs of a profile: off, Monte Carlo or worst case, and their settings.</summary>
public sealed class ToleranceFormViewModel : FormViewModel
{
    public const string Off = "Off";
    public const string MonteCarlo = "Monte Carlo";
    public const string WorstCase = "Worst case";

    private const string Uniform = "Even";
    private const string Normal = "Normal";

    private static readonly string[] Modes = [Off, MonteCarlo, WorstCase];
    private static readonly string[] Distributions = [Uniform, Normal];

    public ToleranceFormViewModel(ToleranceSettings? settings)
    {
        var shown = settings ?? new ToleranceSettings(ToleranceMode.MonteCarlo);
        Remember("runs", shown.Runs.ToString(CultureInfo.InvariantCulture));
        Remember("seed", shown.Seed.ToString(CultureInfo.InvariantCulture));
        Remember("distribution", shown.Distribution == ToleranceDistribution.Normal ? Normal : Uniform);
        Remember("resistors", Format(shown.Resistors));
        Remember("capacitors", Format(shown.Capacitors));
        Remember("inductors", Format(shown.Inductors));
        Reshape(settings?.Mode switch { null => Off, ToleranceMode.WorstCase => WorstCase, _ => MonteCarlo });
    }

    /// <summary>Whether the profile runs with tolerances.</summary>
    public bool IsOff => Text("mode") == Off;

    /// <summary>The settings; null when off. Only valid when <see cref="FormViewModel.IsValid"/>.</summary>
    public ToleranceSettings? Build()
    {
        if (IsOff)
        {
            return null;
        }

        var isRandom = Text("mode") == MonteCarlo;
        return new ToleranceSettings(isRandom ? ToleranceMode.MonteCarlo : ToleranceMode.WorstCase)
        {
            Runs = isRandom ? (int)Number("runs") : Remembered("runs"),
            Seed = isRandom ? (int)Number("seed") : Remembered("seed"),
            Distribution = (isRandom ? Text("distribution") : TextOf("distribution")) == Normal ? ToleranceDistribution.Normal : ToleranceDistribution.Uniform,
            Resistors = Optional("resistors"),
            Capacitors = Optional("capacitors"),
            Inductors = Optional("inductors"),
        };
    }

    private int Remembered(string key) => int.TryParse(TextOf(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 1;

    private protected override void Changed(FieldViewModel field)
    {
        if (field.Key == "mode")
        {
            Reshape(field.Text);
        }

        base.Changed(field);
    }

    /// <summary>The text of a field that stays, or what it was when it was last there.</summary>
    private string Shown(string key) => Field(key)?.Text ?? TextOf(key);

    private void Reshape(string mode)
    {
        var fields = new List<FieldViewModel> { new("mode", "Vary part values", FieldKind.Choice, mode, choices: Modes) };
        if (mode == MonteCarlo)
        {
            fields.Add(new("runs", "Runs", FieldKind.Integer, Shown("runs"), hint: $"Besides the one with the nominal values, up to {ToleranceSettings.MaxRuns.ToString(CultureInfo.InvariantCulture)}"));
            fields.Add(new("distribution", "Spread", FieldKind.Choice, Shown("distribution"), choices: Distributions, hint: "Even: every value within the limits is as likely. Normal: values near the nominal one are likelier, with the limits at three sigma"));
            fields.Add(new("seed", "Seed", FieldKind.Integer, Shown("seed"), hint: "The same seed gives the same values; change it for another set"));
        }

        if (mode != Off)
        {
            fields.Add(new("resistors", "Resistors (%)", FieldKind.Number, Shown("resistors"), optional: true, hint: "For parts without a tol of their own; empty keeps them exact"));
            fields.Add(new("capacitors", "Capacitors (%)", FieldKind.Number, Shown("capacitors"), optional: true, hint: "For parts without a tol of their own; empty keeps them exact"));
            fields.Add(new("inductors", "Inductors (%)", FieldKind.Number, Shown("inductors"), optional: true, hint: "For parts without a tol of their own; empty keeps them exact"));
        }

        SetFields(fields);
        OnPropertyChanged(nameof(IsOff));
    }
}
