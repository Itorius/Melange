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
    public double Dx => X2 - X1;

    public double? Dy => Y1 is { } a && Y2 is { } b ? b - a : null;

    public double? Slope => Dy is { } dy && Dx != 0 ? dy / Dx : null;

    public double? InverseDx => Dx != 0 ? 1 / Dx : null;

    /// <summary>Reads the trace at both cursors (interpolating between samples).</summary>
    public static CursorReadout Compute(PlotTrace trace, double x1, double x2, string xUnit, string yUnit)
    {
        ArgumentNullException.ThrowIfNull(trace);
        return new CursorReadout(trace.Label, xUnit, yUnit, x1, TraceLookup.ValueAt(trace.Source, trace.Start, trace.Count, x1),
            x2, TraceLookup.ValueAt(trace.Source, trace.Start, trace.Count, x2));
    }

    /// <summary>The readout as label/value lines, values in engineering notation with units.</summary>
    public IReadOnlyList<ReadoutRow> Rows =>
    [
        new ReadoutRow("Cursor 1", $"{Format(X1, XUnit)}, {Format(Y1, YUnit)}"),
        new ReadoutRow("Cursor 2", $"{Format(X2, XUnit)}, {Format(Y2, YUnit)}"),
        new ReadoutRow("Δx", Format(Dx, XUnit)),
        new ReadoutRow("Δy", Format(Dy, YUnit)),
        new ReadoutRow("Slope", Format(Slope, SlopeUnit)),
        new ReadoutRow("1/Δx", Format(InverseDx, XUnit == "s" ? "Hz" : XUnit.Length == 0 ? "" : "/" + XUnit)),
    ];

    private string SlopeUnit => XUnit.Length == 0 && YUnit.Length == 0 ? "" : $"{YUnit}/{(XUnit.Length == 0 ? "1" : XUnit)}";

    public static string Format(double? value, string unit) =>
        value is { } v ? EngineeringNotation.FormatDisplay(v, null, 6) + unit : "—";
}
