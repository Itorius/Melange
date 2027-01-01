using System.Globalization;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;
using Melange.Library.Basic;

namespace Melange.Netlist;

/// <summary>
/// Writes the analog function blocks (<see cref="FunctionBlockParts"/>) and checks their values. ngspice gets its own code models
/// (XSPICE), and LTspice sources with a formula that do the same; where there is no such formula the block needs ngspice. A transfer
/// function is written for both as integrators made of controlled sources and capacitors: ngspice's <c>s_xfer</c> starts from rest, so
/// at the operating point and in a DC sweep its output is not the gain times the input, and LTspice's <c>Laplace</c> is inexact in a transient.
/// </summary>
public static class FunctionBlocks
{
    public const string ValueCode = "function-block.value";
    public const string NeedsNgspiceCode = "function-block.needs-ngspice";

    /// <summary>In the names of the parts and nodes that stand for a block, which the readers of results leave out.</summary>
    private const string Kind = "fb";

    /// <summary>Limits that stand for none.</summary>
    private const string Unlimited = "1e12";

    /// <summary>The code model of ngspice divides by this when the divisor is nearer to 0.</summary>
    private const string SmallestDivisor = "1e-10";

    /// <summary>What LTspice has on the line of a resistor without noise; ngspice has <c>noisy=0</c>.</summary>
    private const string Noiseless = "noiseless";

    public static bool IsBlock(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return FunctionBlockParts.All.Contains(definition);
    }

    /// <summary>Why LTspice cannot run a block; null when it can, and for other parts.</summary>
    public static Diagnostic? LTspiceProblem(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var definition = element.Definition;
        var what = definition == FunctionBlockParts.Hysteresis ? "a hysteresis block"
            : definition == FunctionBlockParts.SlewRate ? "a slew rate limiter"
            : definition == FunctionBlockParts.Integrator && (Text(element, "min") ?? Text(element, "max")) is not null ? "an integrator with limits"
            : null;
        return what is null ? null
            : Diagnostic.Error(NeedsNgspiceCode, $"{element.Designator} is {what}, which LTspice cannot run. Choose ngspice as the simulator.").For(element.Origin.Object);
    }

    /// <summary>Why a block cannot be written for any simulator; null when it can, and for other parts. Elaboration reports it.</summary>
    public static Diagnostic? ValueProblem(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return Problems(element.Definition, element.Designator, element.Properties, element.Origin.Object).FirstOrDefault();
    }

    /// <summary>Values that are valid one by one but not together. The value of an expression in braces is not known here, but that it is there is.</summary>
    public static IEnumerable<Diagnostic> Problems(ComponentDefinition definition, string designator, IReadOnlyDictionary<string, string> properties, ObjectId id)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(properties);
        return !IsBlock(definition) ? [] : Messages().Select(m => Diagnostic.Error(ValueCode, $"{designator}: {m}").For(id));

        IEnumerable<string> Messages()
        {
            if (definition == FunctionBlockParts.Transfer)
            {
                var (num, den) = (List("num"), List("den"));
                if (den is null || num is null)
                {
                    yield break;
                }

                if (den.TrueForAll(c => c.IsZero))
                {
                    yield return "the denominator is 0.";
                }
                else if (den[0].IsZero)
                {
                    yield return "the denominator starts with 0. Leave that coefficient out.";
                }
                else if (num.SkipWhile(c => c.IsZero).Count() > den.Count)
                {
                    yield return $"the numerator has a higher power of s (s^{num.SkipWhile(c => c.IsZero).Count() - 1}) than the denominator (s^{den.Count - 1}), so the output would have no limit at high frequencies.";
                }
            }
            else if (definition == FunctionBlockParts.Table)
            {
                var (x, y) = (List("x"), List("y"));
                if (x is null || y is null)
                {
                    yield break;
                }

                if (x.Count != y.Count)
                {
                    yield return $"the table has {x.Count} inputs but {y.Count} outputs. Give each input one output.";
                }
                else if (x.Count < 2)
                {
                    yield return "the table needs at least two points.";
                }
                else if (x.Zip(x.Skip(1)).FirstOrDefault(p => p.First.Number >= p.Second.Number) is { First: not null } pair)
                {
                    yield return $"the inputs of the table have to rise, but {pair.Second.Spice} comes after {pair.First.Spice}.";
                }
            }
            else if (definition == FunctionBlockParts.SlewRate)
            {
                foreach (var name in new[] { "rise", "fall" }.Where(n => Number(n) <= 0))
                {
                    yield return $"the {definition.FindParameter(name)!.NameInText} has to be above 0.";
                }
            }

            else if (definition == FunctionBlockParts.Integrator && (Number("ic") < Number("min") || Number("ic") > Number("max")))
            {
                yield return "the initial value has to be between the lowest and the highest output.";
            }

            foreach (var (low, high) in new[] { ("min", "max"), ("lower", "upper") })
            {
                if (Number(low) >= Number(high))
                {
                    yield return $"the {definition.FindParameter(low)!.NameInText} has to be below the {definition.FindParameter(high)!.NameInText}.";
                }
            }
        }

        double? Number(string name) => definition.ValueOf(name, properties) is { } value ? Term.Parse(definition.SpiceText(name, value)).Number : null;

        // Null when a value does not read, which is reported elsewhere.
        List<Term>? List(string name) =>
            definition.ValueOf(name, properties) is { } value && NumberLists.Split(value) is { Count: > 0 } words && words.TrueForAll(w => w.StartsWith('{') || EngineeringNotation.TryParse(w, out _, out _))
                ? Terms(definition.SpiceText(name, value)) : null;
    }

    /// <summary>The lines of a block for ngspice.</summary>
    public static string ForNgspice(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var definition = element.Definition;
        if (definition == FunctionBlockParts.Transfer)
        {
            return TransferFunction(element, "noisy=0");
        }

        var inputs = element.Nodes[..^1];
        var model =
            definition == FunctionBlockParts.Gain ? $"gain(gain={Value("gain")} in_offset={Text(element, "in_offset") ?? "0"} out_offset={Text(element, "out_offset") ?? "0"})"
            : definition == FunctionBlockParts.Sum || definition == FunctionBlockParts.Sum3 ? $"summer(in_offset=[{Each(_ => "0")}] in_gain=[{Each(i => Value($"gain{i + 1}"))}] out_gain=1 out_offset=0)"
            : definition == FunctionBlockParts.Multiplier ? $"mult(in_offset=[0 0] in_gain=[1 1] out_gain={Value("gain")} out_offset=0)"
            : definition == FunctionBlockParts.Divider ? $"divide(out_gain={Value("gain")} den_lower_limit={SmallestDivisor})"
            : definition == FunctionBlockParts.Limiter ? $"limit(out_lower_limit={Value("min")} out_upper_limit={Value("max")})"
            : definition == FunctionBlockParts.Integrator ? $"int(gain={Value("gain")} out_ic={Value("ic")} out_lower_limit={Text(element, "min") ?? "-" + Unlimited} out_upper_limit={Text(element, "max") ?? Unlimited})"
            : definition == FunctionBlockParts.Differentiator ? $"d_dt(gain={Value("gain")} out_lower_limit=-{Unlimited} out_upper_limit={Unlimited})"
            : definition == FunctionBlockParts.SlewRate ? $"slew(rise_slope={Value("rise")} fall_slope={Value("fall")})"
            : definition == FunctionBlockParts.Hysteresis ? HysteresisModel(element)
            : definition == FunctionBlockParts.Table ? TableModel(element)
            : throw new ArgumentException($"{definition.Reference} is not a function block.", nameof(element));

        // The code models for several inputs take them as one vector; that for a division does not.
        var isVector = definition == FunctionBlockParts.Sum || definition == FunctionBlockParts.Sum3 || definition == FunctionBlockParts.Multiplier;
        var from = string.Join(' ', inputs);
        var name = Name("", element);
        return $"{element.Name} {(isVector ? $"[{from}]" : from)} {element.Nodes[^1]} {name}\n.model {name} {model}";

        string Value(string parameter) => Text(element, parameter)!;
        string Each(Func<int, string> value) => string.Join(' ', inputs.Select((_, i) => value(i)));
    }

    /// <summary>The lines of a block for LTspice, for which <see cref="LTspiceProblem"/> has to be null.</summary>
    public static string ForLTspice(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var definition = element.Definition;
        var inputs = element.Nodes.Select(n => $"V({n})").ToList();
        if (definition == FunctionBlockParts.Transfer)
        {
            return TransferFunction(element, Noiseless);
        }

        if (definition == FunctionBlockParts.Sum || definition == FunctionBlockParts.Sum3)
        {
            return string.Join('\n', Voltage(element, [.. element.Nodes[..^1].Select((n, i) => (Term.Parse(Text(element, $"gain{i + 1}")!), n))]));
        }

        if (definition == FunctionBlockParts.Gain && (Text(element, "in_offset") ?? Text(element, "out_offset")) is null)
        {
            return string.Join('\n', Voltage(element, [(Term.Parse(Text(element, "gain")!), element.Nodes[0])]));
        }

        var formula =
            definition == FunctionBlockParts.Gain ? Gain()
            : definition == FunctionBlockParts.Multiplier ? $"{Factor("gain")}*{inputs[0]}*{inputs[1]}"
            : definition == FunctionBlockParts.Divider ? $"{Factor("gain")}*{inputs[0]}/if(abs({inputs[1]})<{SmallestDivisor},if({inputs[1]}<0,-{SmallestDivisor},{SmallestDivisor}),{inputs[1]})"
            : definition == FunctionBlockParts.Limiter ? $"limit({inputs[0]},{Text(element, "min")},{Text(element, "max")})"
            : definition == FunctionBlockParts.Integrator ? $"idt({Factor("gain")}*{inputs[0]},{Text(element, "ic")})"
            : definition == FunctionBlockParts.Differentiator ? $"{Factor("gain")}*ddt({inputs[0]})"
            : definition == FunctionBlockParts.Table ? $"table({inputs[0]},{string.Join(',', Terms(Text(element, "x")!).Zip(Terms(Text(element, "y")!), (x, y) => $"{x.Spice},{y.Spice}"))})"
            : throw new ArgumentException($"{definition.Reference} is no function block that LTspice can run.", nameof(element));

        // LTspice leaves out the noise of a resistor that leads only to sources with a formula, as if it led nowhere.
        IEnumerable<string> lines =
        [
            $"B{Name("", element)} {element.Nodes[^1]} 0 V={formula}",
            .. element.Nodes[..^1].Distinct().Where(n => n != "0").Select((n, i) => $"R{Name($"r{i + 1}", element)} {n} 0 {Unlimited} {Noiseless}"),
        ];
        return string.Join('\n', lines);

        string Factor(string parameter) => $"({Text(element, parameter)})";

        string Gain()
        {
            var input = Text(element, "in_offset") is null ? inputs[0] : $"({inputs[0]}+{Factor("in_offset")})";
            return $"{Factor("gain")}*{input}{(Text(element, "out_offset") is null ? "" : "+" + Factor("out_offset"))}";
        }
    }

    /// <summary>
    /// The code model switches along a slope around the middle, moved up or down by <c>hyst</c>. Melange makes the slope a hundredth
    /// of the distance between the thresholds, which are its middle.
    /// </summary>
    private static string HysteresisModel(NetlistElement element)
    {
        var (lower, upper) = (Term.Parse(Text(element, "lower")!), Term.Parse(Text(element, "upper")!));
        var half = (upper - lower) * 0.5;
        var middle = lower + half;
        var slope = half * 0.01;
        return $"hyst(in_low={(middle - slope).Spice} in_high={(middle + slope).Spice} hyst={half.Spice} out_lower_limit={Text(element, "min")} out_upper_limit={Text(element, "max")})";
    }

    /// <summary>The code model goes on with the slope of the last two points, so there is one more on each side, as high as its neighbour.</summary>
    private static string TableModel(NetlistElement element)
    {
        var (x, y) = (Terms(Text(element, "x")!), Terms(Text(element, "y")!));
        IEnumerable<Term> inputs = [x[0] - 1, .. x, x[^1] + 1];
        IEnumerable<Term> outputs = [y[0], .. y, y[^1]];
        return $"pwl(x_array=[{string.Join(' ', inputs.Select(t => t.Spice))}] y_array=[{string.Join(' ', outputs.Select(t => t.Spice))}] input_domain=1e-6 fraction=TRUE)";
    }

    /// <summary>
    /// The transfer function as a chain of integrators (the observable canonical form):
    /// <c>y = bn·u + z1</c> and <c>T·dzk/dt = b(n-k)·u - a(n-k)·y + z(k+1)</c>. Each <c>z</c> is the voltage of a capacitor of <c>T</c> farads
    /// that current sources charge. <c>T</c> is a time from the coefficients, so that voltages and currents have usual sizes.
    /// The coefficients are divided by that of the highest power.
    /// </summary>
    private static string TransferFunction(NetlistElement element, string noiseless)
    {
        // The lowest power first, without a factor s that is in both.
        var num = Terms(Text(element, "num")!).SkipWhile(c => c.IsZero).Reverse().ToList();
        var den = Terms(Text(element, "den")!).AsEnumerable().Reverse().ToList();
        while (num.Count > 1 && den.Count > 1 && num[0].IsZero && den[0].IsZero)
        {
            num.RemoveAt(0);
            den.RemoveAt(0);
        }

        var order = den.Count - 1;
        var time = TimeOf(den);
        var gain = Term.Parse(Text(element, "gain")!);
        var (input, output) = (element.Nodes[0], element.Nodes[1]);
        List<string> lines = [.. Voltage(element, (Scaled(num, order) * gain, input), (order > 0 ? new Term(1) : new Term(0), State(1)))];
        for (var k = 1; k <= order; k++)
        {
            (Term Gain, string Node)[] currents = [(Scaled(num, order - k) * gain, input), (new Term(0) - Scaled(den, order - k), output), (k < order ? new Term(1) : new Term(0), State(k + 1))];
            lines.AddRange(currents.Where(c => !c.Gain.IsZero).Select((c, i) => $"G{Name($"{k}x{i + 1}", element)} 0 {State(k)} {c.Node} 0 {c.Gain.Spice}"));
            lines.Add($"C{State(k)} {State(k)} 0 {time.Spice}");

            // Without a path to ground there is no operating point. This one moves a pole by 1e-12 of its frequency.
            lines.Add($"R{State(k)} {State(k)} 0 {Unlimited} {noiseless}");
        }

        return string.Join('\n', lines);

        Term Scaled(List<Term> coefficients, int power) =>
            power >= coefficients.Count ? new Term(0) : coefficients[power] * time.Power(order - power) / den[order];

        string State(int k) => Name(k.ToString(CultureInfo.InvariantCulture), element);
    }

    /// <summary>
    /// The time that the coefficients of a denominator, the lowest power first, amount to. It only has to be of the right size. An
    /// expression may turn out to be 0, so it is not divided by: with it the time is at most 1 s.
    /// </summary>
    private static Term TimeOf(List<Term> den)
    {
        var (order, highest) = (den.Count - 1, den[^1]);
        if (den.FindIndex(0, order, c => c.Number is { } n && n != 0) is >= 0 and var known)
        {
            return (highest / den[known]).Root(order - known);
        }

        return den.FindIndex(0, order, c => c.Number is null) is >= 0 and var unknown
            ? (highest.Size / (highest.Size + den[unknown].Size)).Root(order - unknown)
            : new Term(1);
    }

    /// <summary>The output as a sum of voltages, each with a gain: one source for each, on top of each other.</summary>
    private static IEnumerable<string> Voltage(NetlistElement element, params (Term Gain, string Node)[] terms)
    {
        var used = terms.Where(t => !t.Gain.IsZero).DefaultIfEmpty((new Term(0), "0")).ToList();
        return used.Select((t, i) => $"E{Name($"s{i + 1}", element)} {(i == 0 ? element.Nodes[^1] : Between(i))} {(i == used.Count - 1 ? "0" : Between(i + 1))} {t.Item2} 0 {t.Item1.Spice}");

        string Between(int i) => Name($"s{i}", element);
    }

    /// <summary>A name for a part or node that stands for a block.</summary>
    private static string Name(string what, NetlistElement element) => $"{Parasitics.Added}{Kind}{what}_{element.Name}";

    /// <summary>A value in SPICE notation; null for an optional one that is not given.</summary>
    private static string? Text(NetlistElement element, string parameter) =>
        element.Definition.ValueOf(parameter, element.Properties) is { } value ? element.Definition.SpiceText(parameter, value) : null;

    private static List<Term> Terms(string values) => [.. NumberLists.Split(values).Select(Term.Parse)];

    /// <summary>A number, calculated here, or an expression for the simulator to calculate.</summary>
    private sealed record Term(double? Number, string Expression)
    {
        public Term(double number)
            : this(number, number.ToString("G15", CultureInfo.InvariantCulture))
        {
        }

        public bool IsZero => Number == 0;

        /// <summary>For the netlist: a number, or the expression in braces.</summary>
        public string Spice => Number is null ? $"{{{Expression}}}" : Expression;

        /// <summary>Reads a value in SPICE notation.</summary>
        public static Term Parse(string value) =>
            EngineeringNotation.TryParseNumber(value, ScaleRules.Spice, out var number, out _) ? new Term(number, value)
            : new Term(null, value.StartsWith('{') && value.EndsWith('}') ? value[1..^1] : value);

        public static Term operator +(Term a, Term b) => Of(a, b, '+', (x, y) => x + y);

        public static Term operator -(Term a, Term b) => Of(a, b, '-', (x, y) => x - y);

        public static Term operator *(Term a, Term b) => a.IsZero || b.IsZero ? new Term(0) : a.Number == 1 ? b : b.Number == 1 ? a : Of(a, b, '*', (x, y) => x * y);

        public static Term operator /(Term a, Term b) => a.IsZero || b.Number == 1 ? a : Of(a, b, '/', (x, y) => x / y);

        public static Term operator +(Term a, double b) => a + new Term(b);

        public static Term operator -(Term a, double b) => a - new Term(b);

        public static Term operator *(Term a, double b) => a * new Term(b);

        public Term Size => Number is { } number ? new Term(Math.Abs(number)) : new Term(null, $"abs({Expression})");

        public Term Power(int exponent) => exponent == 0 ? new Term(1) : exponent == 1 ? this
            : Number is { } number ? new Term(Math.Pow(number, exponent))
            : new Term(null, string.Create(CultureInfo.InvariantCulture, $"({Expression})**{exponent}"));

        /// <summary>The root of the size, without the sign.</summary>
        public Term Root(int degree) => Number is { } number ? new Term(Math.Pow(Math.Abs(number), 1.0 / degree))
            : new Term(null, degree == 1 ? $"abs({Expression})" : string.Create(CultureInfo.InvariantCulture, $"abs({Expression})**(1/{degree})"));

        private static Term Of(Term a, Term b, char sign, Func<double, double, double> calculate) =>
            a.Number is { } x && b.Number is { } y ? new Term(calculate(x, y)) : new Term(null, $"({a.Expression}){sign}({b.Expression})");
    }
}
