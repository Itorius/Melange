using Melange.Core.Units;
using Melange.Results.Decimation;

namespace Melange.Controls.Plotting;

/// <summary>One line of a cursor readout.</summary>
public sealed record ReadoutRow(string Label, string Value);

/// <summary>
/// The readout of the two cursors on a trace: their positions, differences, slope and 1/Δx. A
/// value is null where it does not exist (a cursor outside the trace's x range, Δx = 0).
/// </summary>
public sealed record CursorReadout(string TraceName, string XUnit, string YUnit, double X1, double? Y1, double X2, double? Y2)
{
    /// <summary>The paired trace's values at the cursors (the phase of an AC trace), when there is one.</summary>
    public (double? Y1, double? Y2, string Unit)? Paired { get; init; }

    public double Dx => X2 - X1;

    public double? Dy => Y1 is { } a && Y2 is { } b ? b - a : null;

    public double? Slope => Dy is { } dy && Dx != 0 ? dy / Dx : null;

    public double? InverseDx => Dx != 0 ? 1 / Dx : null;

    /// <summary>Reads the trace at both cursors (interpolating between samples).</summary>
    public static CursorReadout Compute(PlotTrace trace, double x1, double x2, string xUnit, string yUnit, string pairedUnit = "")
    {
        ArgumentNullException.ThrowIfNull(trace);
        return new CursorReadout(trace.Label, xUnit, yUnit, x1, ValueAt(trace, x1), x2, ValueAt(trace, x2))
        {
            Paired = trace.Paired is { } paired ? (ValueAt(paired, x1), ValueAt(paired, x2), pairedUnit) : null,
        };

        static double? ValueAt(PlotTrace t, double x) => TraceLookup.ValueAt(t.Source, t.Start, t.Count, x);
    }

    /// <summary>The readout as label/value lines, values in engineering notation with units.</summary>
    public IReadOnlyList<ReadoutRow> Rows
    {
        get
        {
            var rows = new List<ReadoutRow>
            {
                new("Cursor 1", $"{Format(X1, XUnit)}, {Format(Y1, YUnit)}{PairedValue(Paired?.Y1)}"),
                new("Cursor 2", $"{Format(X2, XUnit)}, {Format(Y2, YUnit)}{PairedValue(Paired?.Y2)}"),
                new("Δx", Format(Dx, XUnit)),
                new("Δy", Format(Dy, YUnit)),
            };
            if (Paired is { } paired)
            {
                rows.Add(new("Δ" + (paired.Unit == "°" ? "phase" : "y right"), Format(paired.Y2 - paired.Y1, paired.Unit)));
            }

            rows.Add(new("Slope", Format(Slope, SlopeUnit)));
            rows.Add(new("1/Δx", Format(InverseDx, XUnit switch { "s" => "Hz", "Hz" => "s", "" => "", _ => "/" + XUnit })));
            return rows;
        }
    }

    private string PairedValue(double? value) => Paired is { } paired ? ", " + Format(value, paired.Unit) : "";

    private string SlopeUnit => XUnit.Length == 0 && YUnit.Length == 0 ? "" : $"{YUnit}/{(XUnit.Length == 0 ? "1" : XUnit)}";

    public static string Format(double? value, string unit) =>
        value is { } v ? EngineeringNotation.FormatDisplay(v, null, 6) + unit : "—";
}
