using System.Collections.Immutable;
using Melange.Core;
using Melange.Library.Basic;

namespace Melange.Library.Tests;

public class BasicLibraryTests
{
    private static readonly ObjectId Instance = ObjectId.NewId();

    private static Dictionary<string, string> Props(params (string Name, string Value)[] items) =>
        items.ToDictionary(i => i.Name, i => i.Value, StringComparer.OrdinalIgnoreCase);

    public static TheoryData<string, string, string[], (string, string)[], string?, string> Lines => new()
    {
        { "resistor", "R1", ["in", "out"], [("value", "4k7")], null, "R1 in out 4.7k" },
        { "resistor", "R1", ["in", "out"], [("value", "1M")], null, "R1 in out 1meg" }, // M typed in Melange is mega
        { "resistor", "R1", ["in", "out"], [("value", "2m")], null, "R1 in out 2m" },
        { "resistor", "Rload", ["out", "0"], [("value", "{R*2}")], null, "Rload out 0 {R*2}" },
        { "resistor", "1", ["a", "b"], [("Value", "10")], null, "R1 a b 10" },
        { "capacitor", "C1", ["out", "0"], [("value", "100n")], null, "C1 out 0 100n" },
        { "capacitor", "C1", ["out", "0"], [("value", "100n"), ("ic", "1")], null, "C1 out 0 100n ic=1" },
        { "inductor", "L1", ["a", "b"], [("value", "10u")], null, "L1 a b 10u" },
        { "inductor", "L1", ["a", "b"], [("value", "10u"), ("rser", "0")], "ltspice", "L1 a b 10u Rser=0" },
        { "inductor", "L1", ["a", "b"], [("value", "10u"), ("rser", "1"), ("rpar", "1M"), ("cpar", "2p")], "ltspice", "L1 a b 10u Rser=1 Rpar=1meg Cpar=2p" },
        { "capacitor", "C1", ["a", "b"], [("value", "1u"), ("ic", "2"), ("rser", "10m"), ("lser", "1n"), ("rpar", "{r}"), ("cpar", "1p")], "ltspice", "C1 a b 1u ic=2 Rser=10m Lser=1n Rpar={r} Cpar=1p" },
        { "voltage", "V1", ["in", "0"], [("value", "5")], null, "V1 in 0 5" },
        { "voltage", "V1", ["in", "0"], [], null, "V1 in 0 0" },
        { "voltage", "V1", ["in", "0"], [("value", "PULSE(0 1 0 1n 1n 5u 10u)")], null, "V1 in 0 PULSE(0 1 0 1n 1n 5u 10u)" },
        { "voltage", "V1", ["in", "0"], [("value", "SINE(0 1 1k)"), ("ac", "1")], null, "V1 in 0 SINE(0 1 1k) AC 1" },
        { "voltage", "V1", ["in", "0"], [("value", "pulse(0, 1M, {td}, 1n)")], null, "V1 in 0 PULSE(0 1meg {td} 1n)" },
        { "voltage", "V1", ["in", "0"], [("value", "PWL(0 1 1m 1 +1n 5)")], null, "V1 in 0 PWL(0 1 1m 1 +1n 5)" },
        { "voltage", "Vin", ["in", "0"], [("ac", "1 90")], null, "Vin in 0 0 AC 1 90" },
        { "rfport", "V1", ["in", "0"], [], "ngspice", "V1 in 0 0 portnum 1 z0 50" },
        { "rfport", "V2", ["out", "0"], [("number", "2"), ("z0", "75"), ("value", "1")], "ngspice", "V2 out 0 1 portnum 2 z0 75" },
        { "rfport", "V1", ["in", "0"], [("z0", "75"), ("ac", "1")], "ltspice", "V1 in 0 0 AC 1 Rser=75" },
        { "current", "I1", ["0", "out"], [("value", "1m")], null, "I1 0 out 1m" },
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void Definitions_render_their_element_line(string definition, string designator, string[] nodes, (string, string)[] properties, string? dialect, string expected)
    {
        var line = BasicLibrary.Find(definition)!.Render(Instance, designator, nodes, Props(properties), dialect);

        Assert.Empty(line.Diagnostics);
        Assert.Equal(expected, line.Text);
    }

    [Fact]
    public void Missing_required_parameter_references_the_instance()
    {
        var line = BasicLibrary.Resistor.Render(Instance, "R1", ["a", "b"], Props());

        Assert.Null(line.Text);
        var diagnostic = Assert.Single(line.Diagnostics);
        Assert.Equal(LibraryCodes.MissingParameter, diagnostic.Code);
        Assert.Equal([Instance], diagnostic.Objects);
        Assert.Contains("R1", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("resistor", "value", "4k7%")]
    [InlineData("resistor", "value", "1k\n.op")]
    [InlineData("voltage", "value", "PULSE(0 1")]
    [InlineData("voltage", "value", "RANDOM(1)")]
    [InlineData("voltage", "ac", "1\r\n.op")]
    [InlineData("voltage", "ac", "1x%")]
    [InlineData("voltage", "value", "PULSE(0 1) R2 a b (1k)")]
    [InlineData("voltage", "value", "PULSE(0 abc)")]
    public void Invalid_values_are_reported(string definition, string parameter, string value)
    {
        var properties = Props(("value", "1"));
        properties[parameter] = value;
        var line = BasicLibrary.Find(definition)!.Render(Instance, "X1", ["a", "b"], properties);

        Assert.Null(line.Text);
        Assert.Equal(LibraryCodes.InvalidParameter, Assert.Single(line.Diagnostics).Code);
    }

    [Fact]
    public void Misencoded_micro_sign_is_a_warning()
    {
        var line = BasicLibrary.Capacitor.Render(Instance, "C1", ["a", "b"], Props(("value", "1Âµ")));

        Assert.Equal("C1 a b 1", line.Text);
        var diagnostic = Assert.Single(line.Diagnostics);
        Assert.Equal(LibraryCodes.SuspiciousParameter, diagnostic.Code);
        Assert.False(diagnostic.IsError);
    }

    [Fact]
    public void Parameter_the_dialect_ignores_is_a_warning()
    {
        var line = BasicLibrary.Inductor.Render(Instance, "L1", ["a", "b"], Props(("value", "10u"), ("rser", "0")), "ngspice");

        Assert.Equal("L1 a b 10u", line.Text);
        Assert.Equal(LibraryCodes.UnusedParameter, Assert.Single(line.Diagnostics).Code);
    }

    [Theory]
    [InlineData("R 1", "a", "b")]
    [InlineData("", "a", "b")]
    [InlineData("R1", "out\n.op", "b")]
    [InlineData("R1", "", "b")]
    public void Invalid_designators_and_nodes_are_reported(string designator, string node1, string node2)
    {
        var line = BasicLibrary.Resistor.Render(Instance, designator, [node1, node2], Props(("value", "1k")));

        Assert.Null(line.Text);
        Assert.Equal(LibraryCodes.InvalidName, Assert.Single(line.Diagnostics).Code);
    }

    [Fact]
    public void Every_parameter_has_a_name_in_words()
    {
        Assert.All(BasicLibrary.All.SelectMany(d => d.Parameters), p => Assert.NotNull(p.DisplayName));
        Assert.Equal("series resistance", BasicLibrary.Capacitor.FindParameter("rser")!.NameInText);
        Assert.Equal("AC magnitude and phase", BasicLibrary.VoltageSource.FindParameter("ac")!.NameInText);
    }

    [Fact]
    public void Dialect_templates_reject_case_duplicates_and_null()
    {
        var templates = new Dictionary<string, SpiceTemplate>
        {
            ["LTspice"] = SpiceTemplate.Parse("{name}"),
            ["ltspice"] = SpiceTemplate.Parse("{name}"),
        };

        Assert.Throws<ArgumentException>(() => new ComponentDefinition("t", "x", "R", [], [], "{name}") { DialectTemplates = templates.ToImmutableDictionary() });
        Assert.Throws<ArgumentNullException>(() => new ComponentDefinition("t", "x", "R", [], [], "{name}") { DialectTemplates = null! });
    }

    [Fact]
    public void Wrong_node_count_is_reported()
    {
        var line = BasicLibrary.Resistor.Render(Instance, "R1", ["a"], Props(("value", "1k")));

        Assert.Equal(LibraryCodes.PinCount, Assert.Single(line.Diagnostics).Code);
    }

    [Fact]
    public void Ground_renders_no_line()
    {
        var line = BasicLibrary.Ground.Render(Instance, "GND", ["0"], Props());

        Assert.Null(line.Text);
        Assert.Empty(line.Diagnostics);
        Assert.Equal(ComponentKind.Ground, BasicLibrary.Ground.Kind);
    }

    [Fact]
    public void Every_definition_has_pins_and_a_reference()
    {
        Assert.All(BasicLibrary.All, d =>
        {
            Assert.NotEmpty(d.Pins);
            Assert.Equal($"melange-basic:{d.Name}", d.Reference);
            Assert.Equal(d.Pins.Length, d.Pins.Select(p => p.Name).Distinct().Count());
        });
    }

    [Fact]
    public void Template_with_unknown_parameter_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => new ComponentDefinition("test", "bad", "R", [], [], "{name} {resistance}"));
    }
}
