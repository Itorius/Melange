using Melange.Core.Diagnostics;

namespace Melange.Analysis;

/// <summary>
/// DC sweep (<c>.dc</c>) of an independent source's value or the temperature. Values are in the source's unit
/// (volts or amperes) or in °C. Sweeping down is allowed with a negative increment.
/// </summary>
/// <param name="Source">Designator of the swept source, for example <c>V1</c>, or <see cref="Temperature"/>.</param>
/// <param name="Start">First value.</param>
/// <param name="Stop">Last value, reached if the increment divides the range.</param>
/// <param name="Increment">Step between values; negative to sweep down.</param>
public sealed record DcSweep(string Source, double Start, double Stop, double Increment) : SimulationAnalysis
{
    /// <summary>The <see cref="Source"/> that stands for the circuit's temperature, unless a part has that name.</summary>
    public const string Temperature = "temp";

    /// <summary>More points than this is almost certainly a mistake in the increment.</summary>
    public const long MaxPoints = 10_000_000;

    /// <summary>Number of points the sweep produces, or null when the settings are invalid.</summary>
    public long? PointCount
    {
        get
        {
            if (!double.IsFinite(Start) || !double.IsFinite(Stop) || !double.IsFinite(Increment) || Increment == 0)
            {
                return null;
            }

            var steps = (Stop - Start) / Increment;
            if (steps < 0 || steps + 1 > MaxPoints)
            {
                return null;
            }

            // Tolerate rounding relative to the size, so 0..1 in steps of 0.1 is 11 points, not 10.
            return (long)Math.Floor(steps * (1 + 1e-12) + 1e-12) + 1;
        }
    }

    /// <summary>Whether the temperature is swept, in a circuit without a part of that name.</summary>
    public bool IsTemperature => string.Equals(Source, Temperature, StringComparison.OrdinalIgnoreCase);

    internal override void Validate(DiagnosticCollector diagnostics)
    {
        if (string.IsNullOrWhiteSpace(Source))
        {
            diagnostics.Error(AnalysisCodes.DcSource, "A DC sweep needs a source to sweep.");
        }

        if (!double.IsFinite(Start) || !double.IsFinite(Stop))
        {
            diagnostics.Error(AnalysisCodes.DcRange, "The start and stop values must be finite numbers.");
            return;
        }

        if (!double.IsFinite(Increment) || Increment == 0)
        {
            diagnostics.Error(AnalysisCodes.DcIncrement, $"The increment must be a non-zero number (it is {Increment}).");
            return;
        }

        if (Stop != Start && Math.Sign(Stop - Start) != Math.Sign(Increment))
        {
            diagnostics.Error(AnalysisCodes.DcIncrement, $"The increment {Increment} moves away from the stop value: sweeping from {Start} to {Stop} needs a {(Stop > Start ? "positive" : "negative")} increment.");
            return;
        }

        if (PointCount is null)
        {
            diagnostics.Error(AnalysisCodes.DcPoints, $"The sweep would produce more than {MaxPoints:N0} points; check the increment.");
        }
    }
}
