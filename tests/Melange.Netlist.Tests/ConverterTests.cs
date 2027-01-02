using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

/// <summary>The ADC and the DAC of <c>ConverterParts</c>.</summary>
public class ConverterTests
{
    private static readonly SimulationProfile Profile = new("Sine", new Tran(new Time(1e-3)));

    /// <summary>in, ADC A1, the bus n, DAC A2, out.</summary>
    private static Circuit InAndOut((string, string)[] adc, (string, string)[] dac, string bus = "n[2:0]")
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "SINE(1 2 1k)"));
        c.Part("ground", "G1", 0, 64);
        c.Label("in", 0, 0);
        c.Part("adc", "A1", 200, 0, adc);
        c.Label("in", 200, 0);
        c.Label(bus, 312, 0);
        c.Part("dac", "A2", 500, 0, dac);
        c.Wire(312, 0, 500, 0);
        c.Label("out", 612, 0);
        c.Part("resistor", "R1", 800, 0, ("value", "1k"));
        c.Part("ground", "G2", 800, 64);
        c.Label("out", 800, 0);
        return c;
    }

    private static Circuit ThreeBits() => InAndOut([("bits", "3"), ("low", "-1")], [("bits", "3"), ("high", "{top}"), ("settling", "1u")]);

    private static IReadOnlyList<Diagnostic> Problems(Circuit c, INetlistDialect dialect)
    {
        var elaborated = new Elaborator(ComponentCatalog.Basic).Elaborate(c.Document(), Profile, "Converters", dialect);
        return [.. elaborated.Diagnostics, .. dialect.Write(elaborated.Document).Diagnostics];
    }

    private static string Write(Circuit c)
    {
        var elaborated = new Elaborator(ComponentCatalog.Basic).Elaborate(c.Document(), Profile, "Converters", new NgspiceDialect());
        var artifact = new NgspiceDialect().Write(elaborated.Document);
        Assert.All([.. elaborated.Diagnostics, .. artifact.Diagnostics], d => Assert.Equal(NetlistCodes.RenamedNode, d.Code)); // ngspice has no brackets in names
        return artifact.Text;
    }

    [Fact]
    public void Bits_between_converters_are_digital()
    {
        var c = ThreeBits();
        c.Directive(".param top=4");

        Golden.Verify("converters-digital", "ngspice.cir", Write(c));
    }

    [Fact]
    public void A_bit_with_a_resistor_is_a_voltage()
    {
        var c = ThreeBits();
        c.Directive(".param top=4");
        c.Part("resistor", "R2", 1000, 0, ("value", "1k"));
        c.Part("ground", "G3", 1000, 64);
        c.Label("n[1]", 1000, 0);

        Golden.Verify("converters-mixed", "ngspice.cir", Write(c));
    }

    [Fact]
    public void Only_a_netlist_with_a_converter_needs_the_newer_ngspice()
    {
        var gate = new Circuit();
        gate.Part("nand", "A1", 0, 0);

        Assert.True(LogicElements.HasConverters(Write(InAndOut([("bits", "3")], [("bits", "3")]))));
        Assert.False(LogicElements.HasConverters(new NgspiceDialect().Write(new Elaborator(ComponentCatalog.Basic).Elaborate(gate.Document(), Profile, "Gate", new NgspiceDialect()).Document).Text));
    }

    [Fact]
    public void LTspice_cannot_run_them()
    {
        var problems = Problems(InAndOut([("bits", "3")], [("bits", "3")]), new LTspiceDialect());

        Assert.Contains(problems, d => d.IsError && d.Message == "A1 is an ADC, which LTspice cannot run. Choose ngspice as the simulator.");
        Assert.Contains(problems, d => d.IsError && d.Message == "A2 is a DAC, which LTspice cannot run. Choose ngspice as the simulator.");
    }

    [Theory]
    [InlineData("bits", "1", "2 to 24")]
    [InlineData("bits", "25", "2 to 24")]
    [InlineData("bits", "3.5", "2 to 24")]
    [InlineData("bits", "{n}", "2 to 24")]
    [InlineData("high", "0", "highest voltage")]
    [InlineData("low", "6", "highest voltage")]
    [InlineData("settling", "0", "settling time")]
    public void Values_that_cannot_be_are_reported(string parameter, string value, string message)
    {
        var c = new Circuit();
        c.Part("dac", "A1", 0, 0, (parameter, value));

        Assert.Contains(Problems(c, new NgspiceDialect()), d => d.IsError && d.Message.StartsWith("A1", StringComparison.Ordinal) && d.Message.Contains(message, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The bits of a part are the width of its pin, which has to fit the bus.</summary>
    [Fact]
    public void A_bus_of_another_width_is_reported() =>
        Assert.Contains(Problems(InAndOut([("bits", "4")], [("bits", "3")]), new NgspiceDialect()), d => d.IsError);
}
