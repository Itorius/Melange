using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;
using Melange.Library.Basic;

namespace Melange.Netlist;

/// <summary>
/// Writes the logic parts (<see cref="LogicParts"/>), the converters (<see cref="ConverterParts"/>) and the code blocks (<see cref="CodeBlockParts"/>), and checks their values. LTspice gets its A-devices, which work with voltages, and
/// ngspice its event-driven models (XSPICE), with converters where a net is a voltage (<see cref="LogicNets"/>). In both, the delay is
/// from the input at its threshold to the output halfway, and a pulse shorter than the delay of a gate does not get through it.
/// The converters and code blocks are for ngspice only.
/// </summary>
public static class LogicElements
{
    public const string ValueCode = "logic.value";
    public const string JoinedOutputsCode = "logic.joined-outputs";

    /// <summary>In the names of the parts, models and nodes that Melange adds, which the readers of results leave out.</summary>
    internal const string Added = Parasitics.Added + "lg";

    /// <summary>Starts the names of the converters' models, see <see cref="HasConverters"/>.</summary>
    private const string ConverterModel = Added + "bits_";

    /// <summary>The shortest delay and edge that ngspice's models take.</summary>
    private static readonly Term Shortest = Term.Parse("1p");

    public static bool IsLogic(ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return LogicParts.All.Contains(definition) || IsConverter(definition) || definition.Code is not null;
    }

    /// <summary>Whether a part is an ADC or a DAC, which are among the logic parts here.</summary>
    public static bool IsConverter(ComponentDefinition definition) => ConverterParts.IsAdc(definition) || ConverterParts.IsDac(definition);

    /// <summary>Whether a netlist for ngspice has an ADC or a DAC, which not every version can run.</summary>
    public static bool HasConverters(string netlist)
    {
        ArgumentNullException.ThrowIfNull(netlist);
        return netlist.Contains(".model " + ConverterModel, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Why LTspice cannot run a part; null when it can, and for other parts.</summary>
    public static Diagnostic? LTspiceProblem(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Definition.Code is not null ? Diagnostic.Error(FunctionBlocks.NeedsNgspiceCode, $"{element.Designator} is a code block, which LTspice cannot run. Choose ngspice as the simulator.").For(element.Origin.Object)
            : !IsConverter(element.Definition) ? null
            : Diagnostic.Error(FunctionBlocks.NeedsNgspiceCode, $"{element.Designator} is {(ConverterParts.IsAdc(element.Definition) ? "an ADC" : "a DAC")}, which LTspice cannot run. Choose ngspice as the simulator.").For(element.Origin.Object);
    }

    /// <summary>Whether a pin can be on a digital net. The input of a Schmitt trigger is there for voltages in between.</summary>
    internal static bool IsDigital(ComponentDefinition definition, int pin) =>
        IsConverter(definition) ? definition.Pins[pin].Bus is not null : IsLogic(definition) && (definition != LogicParts.SchmittTrigger || definition.Pins[pin].IsOutput);

    /// <summary>Why a part cannot be written; null when it can, and for other parts. Elaboration reports it.</summary>
    public static Diagnostic? ValueProblem(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return Problems(element.Definition, element.Designator, element.Properties, element.Origin.Object).FirstOrDefault();
    }

    /// <summary>Values that are valid one by one but make no logic part. That of an expression in braces is not known here.</summary>
    public static IEnumerable<Diagnostic> Problems(ComponentDefinition definition, string designator, IReadOnlyDictionary<string, string> properties, ObjectId id)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(properties);
        return !IsLogic(definition) ? [] : Messages().Select(m => Diagnostic.Error(ValueCode, $"{designator}: {m}").For(id));

        IEnumerable<string> Messages()
        {
            foreach (var name in new[] { LogicParts.SupplyParameter, LogicParts.EdgeParameter, ConverterParts.SettlingParameter }.Where(n => Number(n) <= 0))
            {
                yield return $"the {NameOf(name)} has to be above 0.";
            }

            foreach (var problem in definition.Code?.Problems ?? [])
            {
                yield return problem.Line > 0 ? $"{definition.Code!.File}:{problem.Line}: {problem.Message}" : problem.Message;
            }

            if (Number(LogicParts.DelayParameter) < 0)
            {
                yield return $"the {NameOf(LogicParts.DelayParameter)} cannot be below 0.";
            }

            foreach (var name in new[] { LogicParts.ThresholdParameter, LogicParts.LowerParameter, LogicParts.UpperParameter }.Where(n => Number(n) <= 0 || Number(n) >= Number(LogicParts.SupplyParameter)))
            {
                yield return $"the {NameOf(name)} has to be between 0 and the {NameOf(LogicParts.SupplyParameter)}.";
            }

            if (IsConverter(definition))
            {
                // What is no value at all is reported as that.
                var bits = definition.ValueOf(ConverterParts.BitsParameter, properties);
                if (ConverterParts.BitsOf(bits) is null && EngineeringNotation.TryParse(bits, out _, out _))
                {
                    yield return $"the number of bits has to be a whole number from {ConverterParts.MinBits} to {ConverterParts.MaxBits}.";
                }

                if (Number(ConverterParts.LowParameter) >= Number(ConverterParts.HighParameter))
                {
                    yield return $"the {NameOf(ConverterParts.LowParameter)} has to be below the {NameOf(ConverterParts.HighParameter)}.";
                }
            }

            if (definition == LogicParts.SchmittTrigger)
            {
                var supply = Number(LogicParts.SupplyParameter);
                if ((Number(LogicParts.LowerParameter) ?? Empty(LogicParts.LowerParameter, supply / 3)) >= (Number(LogicParts.UpperParameter) ?? Empty(LogicParts.UpperParameter, supply * 2 / 3)))
                {
                    yield return $"the {NameOf(LogicParts.LowerParameter)} has to be below the {NameOf(LogicParts.UpperParameter)}.";
                }
            }
        }

        string NameOf(string name) => definition.FindParameter(Own(definition, name))!.NameInText;
        double? Empty(string name, double? value) => definition.ValueOf(Own(definition, name), properties) is null ? value : null;
        double? Number(string name) => definition.FindParameter(Own(definition, name)) is { Name: var own } && definition.ValueOf(own, properties) is { } value ? Term.Parse(definition.SpiceText(own, value)).Number : null;
    }

    /// <summary>What a part calls one of the parameters that the logic parts have.</summary>
    private static string Own(ComponentDefinition definition, string name) => definition.Code is null ? name : CodeBlockParts.Prefix + name;

    /// <summary>
    /// The lines of a part for LTspice: <c>Amelange_lg_A1 in1 in2 in3 in4 in5 inverted output common model</c>. With that name, the
    /// currents of its eight pins, whose numbers are not those of the part, stay out of the results.
    /// </summary>
    public static string ForLTspice(NetlistElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var definition = element.Definition;

        // LTspice leaves out an input on the common node, instead of taking it as low. That is right for an unused pin but not for an
        // input on ground (a D flip-flop would take a high level over), so then the common node is another one at 0 V.
        var common = element.Nodes.Contains("0") ? $"{Added}c_{element.Name}" : "0";
        var nodes = element.Nodes.Select(n => n == PinDefinition.UnusedNode ? common : n).ToList();
        var (model, isInverted) = definition switch
        {
            _ when definition == LogicParts.Inverter => ("BUF", true),
            _ when definition == LogicParts.Buffer => ("BUF", false),
            _ when definition == LogicParts.And => ("AND", false),
            _ when definition == LogicParts.Nand => ("AND", true),
            _ when definition == LogicParts.Or => ("OR", false),
            _ when definition == LogicParts.Nor => ("OR", true),
            _ when definition == LogicParts.Xor => ("XOR", false),
            _ when definition == LogicParts.SchmittTrigger => ("SCHMITT", false),
            _ when definition == LogicParts.DFlipFlop => ("DFLOP", false),
            _ when definition == LogicParts.SrFlipFlop => ("SRFLOP", false),
            _ => throw new ArgumentException($"{definition.Reference} is not a logic part.", nameof(element)),
        };
        List<string> terminals =
            definition == LogicParts.DFlipFlop ? [nodes[0], common, nodes[1], nodes[2], nodes[3], nodes[5], nodes[4]]
            : definition == LogicParts.SrFlipFlop ? [nodes[0], nodes[1], common, common, common, nodes[3], nodes[2]]
            : [nodes[0], nodes.Count > 2 ? nodes[1] : common, common, common, common, isInverted ? nodes[^1] : common, isInverted ? common : nodes[^1]];

        var supply = Supply(element);
        var (lower, upper) = Thresholds(element);
        var threshold = definition == LogicParts.SchmittTrigger ? $"Vt={((lower + upper) * 0.5).Spice} Vh={((upper - lower) * 0.5).Spice}" : $"Ref={lower.Spice}";
        var edge = Edge(element).Spice;
        var line = $"A{Added}_{element.Name} {string.Join(' ', terminals)} {common} {model} Vhigh={supply.Spice} {threshold} Td={Term.Max(Delay(element) - HalfEdge(element), new Term(0)).Spice} Trise={edge} Tfall={edge}";
        return common == "0" ? line : $"{line}\nV{common} {common} 0 0";
    }

    /// <summary>The lines of a part for ngspice.</summary>
    public static string ForNgspice(NetlistElement element, LogicNets nets, CodeBlockUses code)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(nets);
        ArgumentNullException.ThrowIfNull(code);
        var definition = element.Definition;
        var lines = new List<string>();
        var outputs = Enumerable.Range(0, definition.Pins.Length).Where(i => definition.Pins[i].IsOutput && element.Nodes[i] is not (PinDefinition.UnusedNode or "0")).ToList();
        var voltages = outputs.Where(i => !nets.IsDigital(element, i)).ToList();

        // The output of a DAC is a voltage that takes its time on its own.
        if (ConverterParts.IsDac(definition))
        {
            WriteDac();
            return string.Join('\n', lines);
        }

        // A voltage is halfway when half of its edge is over, so its edge starts earlier. A digital net switches at once.
        var early = Term.Max(Delay(element) - HalfEdge(element), Shortest);
        var delay = voltages.Count > 0 ? early : Term.Max(Delay(element), HalfEdge(element));
        if (ConverterParts.IsAdc(definition))
        {
            WriteAdc();
        }
        else if (definition.Code is not null)
        {
            WriteCode();
        }
        else if (definition == LogicParts.SchmittTrigger)
        {
            WriteSchmittTrigger();
        }
        else
        {
            WriteLogic();
        }

        if (voltages.Count > 0)
        {
            lines.Add($"A{Name("o")} [{string.Join(' ', voltages.Select(Output))}] [{string.Join(' ', voltages.Select(i => element.Nodes[i]))}] {Name("o")}");
            lines.Add($".model {Name("o")} {Dac(element)}");
            if (voltages.Count < outputs.Count)
            {
                lines.AddRange(outputs.Except(voltages).Select(i => $"A{Name("w" + definition.Pins[i].Name)} {Output(i)} {nets.NameOf(element, i)} {Name("w")}"));
                lines.Add($".model {Name("w")} d_buffer(rise_delay={HalfEdge(element).Spice} fall_delay={HalfEdge(element).Spice})");
            }
        }

        return string.Join('\n', lines);

        // The digital nodes of the inputs, and the lines that make them of voltages.
        (string[] Inputs, IReadOnlyList<string> Converters) ReadInputs()
        {
            var inputs = new string[definition.Pins.Length];
            var converted = new List<int>();
            foreach (var i in Enumerable.Range(0, definition.Pins.Length).Where(i => !definition.Pins[i].IsOutput))
            {
                inputs[i] = element.Nodes[i] == PinDefinition.UnusedNode ? "null" : nets.IsDigital(element, i) ? nets.NameOf(element, i) : Name("i" + definition.Pins[i].Name);
                if (element.Nodes[i] != PinDefinition.UnusedNode && !nets.IsDigital(element, i))
                {
                    converted.Add(i);
                }
            }

            return (inputs, converted.Count == 0 ? [] :
            [
                $"A{Name("i")} [{string.Join(' ', converted.Select(i => element.Nodes[i]))}] [{string.Join(' ', converted.Select(i => inputs[i]))}] {Name("i")}",
                $".model {Name("i")} {Adc(Thresholds(element).Lower)}",
            ]);
        }

        // The voltage in the range as a number, the highest bit first. What is outside gives the lowest or highest one.
        void WriteAdc()
        {
            lines.Add($"{element.Name} [{element.Nodes[0]}] [{string.Join(' ', AllOutputs())}] {ConverterModel}{element.Name}");
            lines.Add($".model {ConverterModel}{element.Name} adc_bridge(in_low={Value(element, ConverterParts.LowParameter)!.Spice} in_high={Value(element, ConverterParts.HighParameter)!.Spice} rise_delay={delay.Spice} fall_delay={delay.Spice})");
        }

        // A list of nets cannot have "null" for one with nothing on it.
        IEnumerable<string> AllOutputs() => Enumerable.Range(0, definition.Pins.Length).Where(i => definition.Pins[i].IsOutput).Select(i => outputs.Contains(i) ? Output(i) : Name("x" + definition.Pins[i].Name));

        void WriteCode()
        {
            var (inputs, converters) = ReadInputs();
            lines.Add($"{element.Name} {List(inputs.OfType<string>())} {List(AllOutputs())} null {CodeBlockUses.ModelPrefix}{element.Name}");
            lines.Add($".model {CodeBlockUses.ModelPrefix}{element.Name} {code.ModelOf(element, delay.Spice)}");
            lines.AddRange(converters);

            static string List(IEnumerable<string> nodes) => string.Join(' ', nodes) is { Length: > 0 } names ? $"[{names}]" : "null";
        }

        void WriteDac()
        {
            var (inputs, converters) = ReadInputs();
            var settling = Value(element, ConverterParts.SettlingParameter)!.Spice;
            lines.Add($"{element.Name} [{string.Join(' ', inputs[..^1])}] [{element.Nodes[^1]}] {ConverterModel}{element.Name}");
            lines.Add($".model {ConverterModel}{element.Name} dac_bridge(out_low={Value(element, ConverterParts.LowParameter)!.Spice} out_high={Value(element, ConverterParts.HighParameter)!.Spice} t_rise={settling} t_fall={settling})");
            lines.AddRange(converters);
        }

        void WriteLogic()
        {
            var (inputs, converters) = ReadInputs();
            if (definition == LogicParts.DFlipFlop)
            {
                // Preset and clear together change nothing, as in LTspice; ngspice's output would be unknown.
                var (preset, clear) = (inputs[2], inputs[3]);
                if (preset != "null" && clear != "null")
                {
                    lines.Add($"A{Name("s")} [{preset} ~{clear}] {Name("s")} {Name("g")}");
                    lines.Add($"A{Name("r")} [{clear} ~{preset}] {Name("r")} {Name("g")}");
                    lines.Add($".model {Name("g")} d_and(rise_delay=3p fall_delay=1p)");
                    (preset, clear) = (Name("s"), Name("r"));
                }

                lines.Insert(0, $"{element.Name} {inputs[0]} {inputs[1]} {preset} {clear} {Output(4)} {Output(5)} {Name("m")}");
                lines.Insert(1, $".model {Name("m")} {FlipFlop()}");
            }
            else if (definition == LogicParts.SrFlipFlop)
            {
                // R wins. Its delay is between those of S, so that the two are never high together.
                lines.Add($"{element.Name} {Name("s")} {Name("s")} {Name("s")} {Name("r")} {Output(2)} {Output(3)} {Name("m")}");
                lines.Add($".model {Name("m")} {FlipFlop()}");
                lines.Add($"A{Name("s")} [{inputs[0]} ~{inputs[1]}] {Name("s")} {Name("g")}");
                lines.Add($".model {Name("g")} d_and(rise_delay=3p fall_delay=1p)");
                lines.Add($"A{Name("r")} {inputs[1]} {Name("r")} {Name("b")}");
                lines.Add($".model {Name("b")} d_buffer(rise_delay=2p fall_delay=2p)");
            }
            else
            {
                var isGate = definition.Pins.Length > 2;
                lines.Add($"{element.Name} {(isGate ? $"[{inputs[0]} {inputs[1]}]" : inputs[0])} {Output(definition.Pins.Length - 1)} {Name("m")}");
                lines.Add($".model {Name("m")} d_{definition.Name}(rise_delay={delay.Spice} fall_delay={delay.Spice} inertial_delay=true)");
            }

            lines.AddRange(converters);
        }

        // Set above the upper threshold, and reset below the lower one.
        void WriteSchmittTrigger()
        {
            var (lower, upper) = Thresholds(element);
            lines.Add($"{element.Name} {Name("s")} {Name("s")} {Name("s")} ~{Name("r")} {Output(1)} null {Name("m")}");
            lines.Add($".model {Name("m")} {FlipFlop()}");
            lines.Add($"A{Name("s")} [{element.Nodes[0]}] [{Name("s")}] {Name("s")}");
            lines.Add($".model {Name("s")} {Adc(upper)}");
            lines.Add($"A{Name("r")} [{element.Nodes[0]}] [{Name("r")}] {Name("r")}");
            lines.Add($".model {Name("r")} {Adc(lower)}");
        }

        string FlipFlop() => $"d_dff(clk_delay={delay.Spice} set_delay={delay.Spice} reset_delay={delay.Spice} rise_delay=1p fall_delay=1p ic=0)";

        string Output(int pin) => !outputs.Contains(pin) ? "null" : voltages.Count == 0 ? nets.NameOf(element, pin) : Name("o" + definition.Pins[pin].Name);

        // ngspice reads brackets, as in the pin D[3], as those of a list.
        string Name(string what) => $"{Added}{what.ToLowerInvariant().Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal)}_{element.Name}";
    }

    /// <summary>The voltage of a part's high level; null when it is an expression.</summary>
    internal static double? HighLevelOf(NetlistElement element) => Supply(element).Number;

    /// <summary>Whether the high level of one part is above the threshold of another, as far as both are known.</summary>
    internal static bool Reaches(NetlistElement driver, NetlistElement input) => !(Supply(driver).Number <= Thresholds(input).Lower.Number);

    /// <summary>The model that makes the voltage of a part's output.</summary>
    private static string Dac(NetlistElement element) =>
        $"dac_bridge(out_low=0 out_high={Supply(element).Spice} out_undef={(Supply(element) * 0.5).Spice} t_rise={Edge(element).Spice} t_fall={Edge(element).Spice})";

    /// <summary>One threshold: with two, each edge would pass through "unknown", which confuses a clock input.</summary>
    private static string Adc(Term threshold) => $"adc_bridge(in_low={threshold.Spice} in_high={threshold.Spice} rise_delay=1p fall_delay=1p)";

    private static Term Supply(NetlistElement element) => Value(element, LogicParts.SupplyParameter)!;

    private static Term Delay(NetlistElement element) => Value(element, LogicParts.DelayParameter)!;

    private static Term Edge(NetlistElement element) => Value(element, LogicParts.EdgeParameter)!;

    private static Term HalfEdge(NetlistElement element) => Edge(element) * 0.5;

    /// <summary>The two thresholds of a Schmitt trigger, and twice the one of other parts.</summary>
    private static (Term Lower, Term Upper) Thresholds(NetlistElement element)
    {
        var supply = Supply(element);
        if (element.Definition == LogicParts.SchmittTrigger)
        {
            return (Value(element, LogicParts.LowerParameter) ?? (supply / new Term(3)), Value(element, LogicParts.UpperParameter) ?? (supply * 2 / new Term(3)));
        }

        var threshold = Value(element, LogicParts.ThresholdParameter) ?? (supply * 0.5);
        return (threshold, threshold);
    }

    private static Term? Value(NetlistElement element, string parameter) =>
        Own(element.Definition, parameter) is var own && element.Definition.ValueOf(own, element.Properties) is { } value ? Term.Parse(element.Definition.SpiceText(own, value)) : null;
}
