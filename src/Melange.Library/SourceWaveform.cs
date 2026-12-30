using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Melange.Core.Units;

namespace Melange.Library;

/// <summary>The shapes a source can have over time.</summary>
public enum WaveformKind
{
    /// <summary>One constant value.</summary>
    Dc,

    /// <summary>Two levels with ramps between them, once or repeated: <c>PULSE(...)</c>.</summary>
    Pulse,

    /// <summary>A sine that may start late, decay and stop: <c>SINE(...)</c>.</summary>
    Sine,

    /// <summary>An exponential rise and fall: <c>EXP(...)</c>.</summary>
    Exponential,

    /// <summary>A sine whose frequency another sine changes: <c>SFFM(...)</c>.</summary>
    FrequencyModulated,

    /// <summary>Straight lines between points: <c>PWL(...)</c>.</summary>
    Points,
}

/// <summary>A waveform's values over time, to be drawn as straight lines between them.</summary>
public sealed record WaveformSamples(IReadOnlyList<double> Times, IReadOnlyList<double> Values);

/// <summary>
/// The value of a source, taken apart: its kind and the arguments as they were typed, so <see cref="ToString"/> gives
/// the same SPICE text back. For <see cref="WaveformKind.Points"/> the arguments are times and values in turn.
/// </summary>
public sealed partial record SourceWaveform(WaveformKind Kind, ImmutableList<string> Arguments)
{
    /// <summary>How many points a smooth waveform's preview has.</summary>
    private const int SmoothPoints = 2000;

    private static readonly string[] Functions = ["PULSE", "SINE", "SIN", "EXP", "SFFM", "PWL"];

    /// <summary>The arguments of a kind in the order they are written; empty for <see cref="WaveformKind.Points"/>.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="unit">The unit of the source's value: volts or amperes.</param>
    public static IReadOnlyList<ParameterDefinition> FieldsOf(WaveformKind kind, Unit? unit) => kind switch
    {
        WaveformKind.Dc => [Level("Value", unit, "The value at all times")],
        WaveformKind.Pulse =>
        [
            Level("Low", unit, "The value before the pulse and between pulses"),
            Level("High", unit, "The value during the pulse"),
            Time("Delay", "The time until the first pulse starts to rise"),
            Time("Rise time", "From low to high; at 0 the simulator chooses a short time"),
            Time("Fall time", "From high to low; at 0 the simulator chooses a short time"),
            Time("On time", "How long it stays high, without the rise and fall; empty: until the end", null),
            Time("Period", "From one pulse to the next; empty: a single pulse", null),
            new("Cycles", Description: "How many pulses; empty: they never stop"),
        ],
        WaveformKind.Sine =>
        [
            Level("Offset", unit, "The value the sine swings around"),
            Level("Amplitude", unit, "From the offset to the peak"),
            Frequency("Frequency", "Periods per second"),
            Time("Delay", "The time until the sine starts"),
            new("Damping (1/s)", Default: "0", Description: "How fast it decays: after 1/damping it is down to 37 %; 0 keeps the amplitude"),
            new("Phase (°)", Default: "0", Description: "Where in its period the sine starts, in degrees"),
            new("Cycles", Description: "How many periods; empty: it never stops"),
        ],
        WaveformKind.Exponential =>
        [
            Level("Start", unit, "The value at first, which it also falls back to"),
            Level("Target", unit, "The value it rises to"),
            Time("Rise delay", "When the rise starts"),
            Time("Rise time constant", "How fast it rises: 63 % of the way after this time", null, required: true),
            Time("Fall delay", "When the fall starts, from time 0", null, required: true),
            Time("Fall time constant", "How fast it falls: 63 % of the way after this time", null, required: true),
        ],
        WaveformKind.FrequencyModulated =>
        [
            Level("Offset", unit, "The value the sine swings around"),
            Level("Amplitude", unit, "From the offset to the peak"),
            Frequency("Carrier frequency", "The frequency without modulation"),
            new("Modulation index", Required: true, Description: "The largest change of the frequency, divided by the signal frequency"),
            Frequency("Signal frequency", "How often the frequency goes up and down per second"),
        ],
        _ => [],
    };

    private static ParameterDefinition Level(string name, Unit? unit, string description) =>
        new(name, Unit: unit, Required: true, Description: description);

    private static ParameterDefinition Time(string name, string description, string? omitted = "0", bool required = false) =>
        new(name, Unit: Unit.Second, Required: required, Default: omitted, Description: description);

    private static ParameterDefinition Frequency(string name, string description) =>
        new(name, Unit: Unit.Hertz, Required: true, Description: description);

    /// <summary>
    /// Takes a source's value apart. Null for what cannot be: a waveform from a file, one with <c>repeat</c>, or text
    /// that is not a waveform.
    /// </summary>
    public static SourceWaveform? Parse(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
        {
            return new SourceWaveform(WaveformKind.Dc, [""]);
        }

        if (EngineeringNotation.TryParse(value, out _, out _))
        {
            return new SourceWaveform(WaveformKind.Dc, [value]);
        }

        if (!TrySplit(value, out var function, out var inner))
        {
            return null;
        }

        WaveformKind kind = function switch
        {
            "PULSE" => WaveformKind.Pulse,
            "EXP" => WaveformKind.Exponential,
            "SFFM" => WaveformKind.FrequencyModulated,
            "PWL" => WaveformKind.Points,
            _ => WaveformKind.Sine,
        };
        ImmutableList<string> arguments = [.. ArgumentsOf(inner)];
        return kind == WaveformKind.Points
            ? arguments.Count % 2 == 0 ? new SourceWaveform(kind, arguments) : null
            : arguments.Count <= FieldsOf(kind, null).Count ? new SourceWaveform(kind, arguments) : null;
    }

    /// <summary>Whether a value comes from a parameter or an expression, which only the simulation knows.</summary>
    public bool UsesParameters => Arguments.Any(a => EngineeringNotation.TryParse(a, out var value, out _) && value.IsExpression);

    /// <summary>The SPICE text. Empty arguments at the end are left out, and those before are written as 0.</summary>
    public override string ToString()
    {
        var count = Arguments.FindLastIndex(a => a.Trim().Length > 0) + 1;
        var arguments = Arguments.Take(count).Select(a => a.Trim() is { Length: > 0 } given ? given : "0");
        return Kind switch
        {
            WaveformKind.Dc => string.Concat(arguments),
            WaveformKind.Pulse => $"PULSE({string.Join(' ', arguments)})",
            WaveformKind.Sine => $"SINE({string.Join(' ', arguments)})",
            WaveformKind.Exponential => $"EXP({string.Join(' ', arguments)})",
            WaveformKind.FrequencyModulated => $"SFFM({string.Join(' ', arguments)})",
            _ => $"PWL({string.Join(' ', arguments)})",
        };
    }

    /// <summary>
    /// The waveform over a time that shows its shape (two periods of a pulse, three of a sine), or null with the reason
    /// in <paramref name="problem"/>: something is missing, or has a value only the simulation knows.
    /// </summary>
    /// <param name="problem">Why there are no samples; null when there are.</param>
    /// <param name="evaluate">Gives the value of an expression of parameters, or null when it has none before the simulation.</param>
    public WaveformSamples? Sample(out string? problem, Func<string, double?>? evaluate = null)
    {
        problem = null;
        var numbers = new double?[Math.Max(Arguments.Count, FieldsOf(Kind, null).Count)];
        for (var i = 0; i < Arguments.Count; i++)
        {
            var text = Arguments[i].Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (!EngineeringNotation.TryParse(text, out var value, out _))
            {
                problem = $"'{text}' is not a number.";
                return null;
            }

            if (value.IsExpression && evaluate?.Invoke(value.Expression!) is { } worked)
            {
                numbers[i] = worked;
                continue;
            }

            if (value.IsExpression)
            {
                problem = $"No preview: {text} gets its value when the simulation runs.";
                return null;
            }

            numbers[i] = value.Number;
        }

        var fields = FieldsOf(Kind, null);
        for (var i = 0; i < fields.Count; i++)
        {
            if (fields[i].Required && numbers[i] is null)
            {
                problem = $"{fields[i].Name} is missing.";
                return null;
            }

            if (fields[i].Unit == Unit.Second && numbers[i] < 0)
            {
                problem = $"{fields[i].Name} cannot be negative.";
                return null;
            }

            if (fields[i].Unit == Unit.Hertz && !(numbers[i] > 0))
            {
                problem = $"{fields[i].Name} must be more than 0.";
                return null;
            }
        }

        return Kind switch
        {
            WaveformKind.Dc => new([0, 1e-3], [numbers[0]!.Value, numbers[0]!.Value]),
            WaveformKind.Pulse => SamplePulse(numbers, out problem),
            WaveformKind.Sine => SampleSine(numbers),
            WaveformKind.Exponential => SampleExponential(numbers, out problem),
            WaveformKind.FrequencyModulated => SampleModulated(numbers),
            _ => SamplePoints(numbers, out problem),
        };
    }

    private static WaveformSamples? SamplePulse(double?[] numbers, out string? problem)
    {
        problem = null;
        var (low, high) = (numbers[0]!.Value, numbers[1]!.Value);
        var (delay, rise, fall) = (numbers[2] ?? 0, numbers[3] ?? 0, numbers[4] ?? 0);
        var (on, period) = (numbers[5], numbers[6] is > 0 ? numbers[6] : null);
        if ((on, period) is (null, not null) || (period is null && numbers[7] is not null))
        {
            problem = on is null ? "On time is missing: the pulse repeats." : "Period is missing: the cycles need one.";
            return null;
        }

        var top = delay + rise;
        var points = new Polyline();
        points.Add(0, low);
        if (on is not { } width)
        {
            // It rises and stays.
            points.Add(delay, low);
            points.Add(top, high);
            points.Add(top + Rest(top), high);
            return points.Samples;
        }

        var length = rise + width + fall;
        if (period < length * (1 - 1e-9))
        {
            problem = "The period is shorter than the rise, on and fall times together.";
            return null;
        }

        var count = period is null ? 1 : numbers[7] is { } cycles and > 0 ? Math.Min(2, (int)Math.Ceiling(cycles)) : 2;
        for (var i = 0; i < count; i++)
        {
            var start = delay + (i * (period ?? 0));
            points.Add(start, low);
            points.Add(start + rise, high);
            points.Add(start + rise + width, high);
            points.Add(start + length, low);
        }

        points.Add(period is { } p ? delay + (count * p) : delay + length + Rest(length), low);
        return points.Samples;

        static double Rest(double shown) => shown > 0 ? shown * 0.3 : 1e-3;
    }

    private static WaveformSamples SampleSine(double?[] numbers)
    {
        var (offset, amplitude, frequency) = (numbers[0]!.Value, numbers[1]!.Value, numbers[2]!.Value);
        var (delay, damping, phase) = (numbers[3] ?? 0, numbers[4] ?? 0, (numbers[5] ?? 0) * Math.PI / 180);
        var stop = numbers[6] is { } cycles and > 0 ? cycles / frequency : double.PositiveInfinity;
        var shown = 3 / frequency;
        return Smooth(delay, delay + shown, t =>
        {
            // It holds its first value before it starts, and its last after its cycles.
            var elapsed = Math.Clamp(t - delay, 0, stop);
            return offset + (amplitude * Math.Exp(-elapsed * damping) * Math.Sin((2 * Math.PI * frequency * elapsed) + phase));
        });
    }

    private static WaveformSamples? SampleExponential(double?[] numbers, out string? problem)
    {
        var (start, target, rise, riseConstant) = (numbers[0]!.Value, numbers[1]!.Value, numbers[2] ?? 0, numbers[3]!.Value);
        var (fall, fallConstant) = (numbers[4]!.Value, numbers[5]!.Value);
        problem = riseConstant == 0 || fallConstant == 0 ? "The time constants must be more than 0." : null;
        return problem is not null
            ? null
            : Smooth(0, Math.Max(rise + riseConstant, fall) + (5 * fallConstant), t =>
                start + ((target - start) * (Part(t, rise, riseConstant) - Part(t, fall, fallConstant))));

        static double Part(double t, double from, double constant) => t <= from ? 0 : 1 - Math.Exp(-(t - from) / constant);
    }

    private static WaveformSamples SampleModulated(double?[] numbers)
    {
        var (offset, amplitude, carrier) = (numbers[0]!.Value, numbers[1]!.Value, numbers[2]!.Value);
        var (index, signal) = (numbers[3]!.Value, numbers[4]!.Value);

        // Two periods of the signal, unless that is more of the carrier than can be seen.
        return Smooth(0, Math.Min(2 / signal, 60 / carrier), t =>
            offset + (amplitude * Math.Sin((2 * Math.PI * carrier * t) + (index * Math.Sin(2 * Math.PI * signal * t)))));
    }

    private WaveformSamples? SamplePoints(double?[] numbers, out string? problem)
    {
        problem = null;
        if (Arguments.Count == 0)
        {
            problem = "Add at least one point.";
            return null;
        }

        var points = new Polyline();
        var last = 0.0;
        for (var i = 0; i + 1 < Arguments.Count; i += 2)
        {
            if (numbers[i] is not { } time || numbers[i + 1] is not { } value)
            {
                problem = $"Point {(i / 2) + 1} needs a time and a value.";
                return null;
            }

            // +1n is a time after the point before it.
            time += Arguments[i].TrimStart().StartsWith('+') ? last : 0;
            if (time < last)
            {
                problem = $"Point {(i / 2) + 1} is earlier than the point before it.";
                return null;
            }

            if (i == 0)
            {
                points.Add(0, value);
            }

            points.Add(time, value);
            last = time;
        }

        points.Add(last > 0 ? last * 1.1 : 1e-3, points.Samples.Values[^1]);
        return points.Samples;
    }

    private static WaveformSamples Smooth(double from, double to, Func<double, double> value)
    {
        var points = new Polyline();
        points.Add(0, value(0));
        for (var i = 0; i <= SmoothPoints; i++)
        {
            var t = from + ((to - from) * i / SmoothPoints);
            points.Add(t, value(t));
        }

        return points.Samples;
    }

    private sealed class Polyline
    {
        private readonly List<double> _times = [];
        private readonly List<double> _values = [];

        public WaveformSamples Samples => new(_times, _values);

        public void Add(double time, double value)
        {
            _times.Add(time);
            _values.Add(value);
        }
    }

    /// <summary>Splits <c>PULSE(0 1)</c> into <c>PULSE</c> and <c>0 1</c>; false when the text is not one known function.</summary>
    internal static bool TrySplit(string value, out string function, out string inner)
    {
        (function, inner) = ("", "");
        var open = value.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !value.EndsWith(')') || !Functions.Contains(value[..open].Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        // The parentheses must balance, and the first one must close only at the very end.
        var depth = 0;
        for (var i = open; i < value.Length; i++)
        {
            depth += value[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth < 0 || (depth == 0 && i != value.Length - 1))
            {
                return false;
            }
        }

        (function, inner) = (value[..open].Trim().ToUpperInvariant(), value[(open + 1)..^1]);
        return true;
    }

    /// <summary>LTspice's PWL from a file or with repeats, and .wav input: its own syntax, kept as written.</summary>
    public static bool IsLTspiceForm(string? text) => LTspiceForm().IsMatch((text ?? "").Trim());

    [GeneratedRegex(@"^(PWL\s+(file\s*=|repeat\b)|wavefile\s*=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LTspiceForm();

    /// <summary>Splits at spaces and commas outside braces and parentheses, so <c>{a + max(b, c)}</c> stays one argument.</summary>
    internal static IEnumerable<string> ArgumentsOf(string text)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            depth += c switch { '{' or '(' => 1, '}' or ')' => -1, _ => 0 };
            if (i == text.Length || (depth <= 0 && c is ' ' or ','))
            {
                if (i > start)
                {
                    yield return text[start..i];
                }

                start = i + 1;
            }
        }
    }
}
