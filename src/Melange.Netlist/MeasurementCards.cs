using System.Globalization;
using Melange.Analysis;
using Melange.Core.Units;

namespace Melange.Netlist;

/// <summary>Writes a profile's measurements as <c>.meas</c> lines.</summary>
public static class MeasurementCards
{
    /// <summary>The signals a measurement reads.</summary>
    public static IEnumerable<string> Vectors(Measurement measurement) => measurement switch
    {
        RangeMeasurement range => [range.Vector],
        ValueAtMeasurement at => [at.Vector],
        ValueWhenMeasurement valueWhen => [valueWhen.Vector, valueWhen.When.Vector],
        IntervalMeasurement interval => [interval.Trigger.Vector, interval.Target.Vector],
        _ => [],
    };

    /// <summary>
    /// <c>.meas &lt;analysis&gt; &lt;name&gt; ...</c> in LTspice's syntax and netlist names, or null for a measurement or analysis it
    /// has no form for. <see cref="MeasurementDirective"/> reads it back.
    /// </summary>
    public static string? Write(NetlistDocument document, Measurement measurement)
    {
        var analysis = document.Profile.Analysis switch
        {
            OperatingPoint => "OP",
            DcSweep => "DC",
            Ac => "AC",
            Tran => "TRAN",
            Noise => "NOISE",
            SParameters => "SP",
            _ => null,
        };
        string Vector(string vector) => NetlistNames.MapResult(document, vector) ?? vector;
        string WhenText(Crossing crossing) =>
            $"{Vector(crossing.Vector)}={EngineeringNotation.FormatSpice(crossing.Level)} {Edge(crossing.Edge)}={(crossing.Occurrence is { } n ? n.ToString(CultureInfo.InvariantCulture) : "LAST")}";

        var body = measurement switch
        {
            RangeMeasurement range => $"{Statistic(range.Statistic)} {Vector(range.Vector)}"
                + (range.From is { } from ? $" FROM={EngineeringNotation.FormatSpice(from)}" : "")
                + (range.To is { } to ? $" TO={EngineeringNotation.FormatSpice(to)}" : ""),
            ValueAtMeasurement at => $"FIND {Vector(at.Vector)}" + (at.At is { } point ? $" AT={EngineeringNotation.FormatSpice(point)}" : ""),
            ValueWhenMeasurement valueWhen => $"FIND {Vector(valueWhen.Vector)} WHEN {WhenText(valueWhen.When)}",
            IntervalMeasurement interval => $"TRIG {TrigTarg(interval.Trigger)} TARG {TrigTarg(interval.Target)}",
            _ => null,
        };
        return analysis is null || body is null ? null : $".meas {analysis} {measurement.Name} {body}";

        // TRIG and TARG take the level as VAL=, unlike WHEN.
        string TrigTarg(Crossing crossing) =>
            $"{Vector(crossing.Vector)} VAL={EngineeringNotation.FormatSpice(crossing.Level)} {Edge(crossing.Edge)}={(crossing.Occurrence is { } n ? n.ToString(CultureInfo.InvariantCulture) : "LAST")}";
    }

    private static string Statistic(RangeStatistic statistic) => statistic switch
    {
        RangeStatistic.Average => "AVG",
        RangeStatistic.Rms => "RMS",
        RangeStatistic.Min => "MIN",
        RangeStatistic.Max => "MAX",
        RangeStatistic.PeakToPeak => "PP",
        _ => "INTEG",
    };

    private static string Edge(CrossingEdge edge) => edge switch
    {
        CrossingEdge.Rise => "RISE",
        CrossingEdge.Fall => "FALL",
        _ => "CROSS",
    };
}
