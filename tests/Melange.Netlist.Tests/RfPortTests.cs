using Melange.Analysis;
using Melange.Core.Units;
using Melange.Library;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

/// <summary>The RF port part, and what S-parameters need of it.</summary>
public class RfPortTests
{
    private static SimulationProfile Profile(bool noise = false) => new("RF", new SParameters(AcSweepType.Decade, 10, new Frequency(1e6), new Frequency(1e9), noise));

    /// <summary>A resistor of 50 Ω between two nets, with the given ports on them in turn.</summary>
    private static (Circuit Circuit, ComponentInstance[] Ports) Ports(params (string, string)[][] ports)
    {
        var c = new Circuit();
        c.Part("resistor", "R1", 0, 0, ("value", "50"));
        c.Label("a", 0, 0);
        c.Label("b", 0, 64);
        var placed = ports.Select((p, i) =>
        {
            var x = 200 * (i + 1);
            c.Label(i % 2 == 0 ? "a" : "b", x, 0);
            c.Part("ground", $"G{i + 1}", x, 64);
            return c.Part("rfport", $"V{i + 1}", x, 0, p);
        }).ToArray();
        return (c, placed);
    }

    private static NetlistArtifact Write(Circuit circuit, SimulationProfile profile, INetlistDialect? dialect = null) =>
        (dialect ?? new NgspiceDialect()).Write(new Elaborator(ComponentCatalog.Basic).Elaborate(circuit.Document(), profile, "RF").Document);

    [Fact]
    public void Ports_are_written_with_their_number_and_impedance_and_nothing_to_save()
    {
        var (c, _) = Ports([("number", "1")], [("number", "2"), ("z0", "75"), ("ac", "1")]);

        var artifact = Write(c, Profile(noise: true) with { Saves = ["V(a)"] });

        Assert.Empty(artifact.Diagnostics);
        Assert.Equal("* RF\nR1 a b 50\nV1 a 0 0 portnum 1 z0 50\nV2 b 0 0 portnum 2 z0 75\n.sp dec 10 1meg 1g 1\n.end\n", artifact.Text);
    }

    [Fact]
    public void In_other_analyses_a_port_is_a_source_with_its_impedance_in_series()
    {
        var (c, _) = Ports([("value", "1"), ("ac", "1")]);
        var ac = new SimulationProfile("AC", new Ac(AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e3)));

        var ngspice = Write(c, ac);
        Assert.Empty(ngspice.Diagnostics);
        Assert.Contains("\nV1 a melange_z0_V1 1 AC 1\nRmelange_z0_V1 melange_z0_V1 0 50 noisy=0\n", ngspice.Text, StringComparison.Ordinal);
        var ltspice = Write(c, ac, new LTspiceDialect());
        Assert.Empty(ltspice.Diagnostics);
        Assert.Contains("\nV1 a 0 1 AC 1 Rser=50\n", ltspice.Text, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string, string> Problems => new()
    {
        { "1", "1", RfPorts.NumberCode, "V1 V2" },
        { "1", "3", RfPorts.NumberCode, "V2" },
        { "2", "3", RfPorts.NumberCode, "V1" },
        { "1", "0", RfPorts.NumberCode, "V2" },
        { "1.5", "1", RfPorts.NumberCode, "V1" },
        { "{n}", "1", RfPorts.NumberCode, "V1" },
    };

    [Theory]
    [MemberData(nameof(Problems))]
    public void Missing_and_repeated_numbers_are_reported_on_the_part(string first, string second, string code, string parts)
    {
        var (c, ports) = Ports([("number", first)], [("number", second)]);

        var found = Write(c, Profile()).Diagnostics;

        Assert.All(found, d => Assert.Equal((code, true), (d.Code, d.IsError)));
        Assert.Equal(parts.Split(' '), found.Select(d => ports.Single(p => d.Objects.Contains(p.Id)).Designator));

        // They matter for S-parameters only.
        Assert.Empty(Write(c, new SimulationProfile("Bias", new OperatingPoint())).Diagnostics);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-50")]
    [InlineData("{Z}")]
    public void The_impedance_has_to_be_a_number_above_0(string impedance)
    {
        var (c, ports) = Ports([("z0", impedance)]);
        var problem = Assert.Single(Write(c, Profile()).Diagnostics);
        Assert.Equal(RfPorts.ImpedanceCode, problem.Code);
        Assert.Equal([ports[0].Id], problem.Objects);
    }

    [Fact]
    public void The_noise_figure_needs_two_ports_and_S_parameters_one()
    {
        Assert.Equal(RfPorts.MissingCode, Assert.Single(Write(Ports().Circuit, Profile()).Diagnostics).Code);
        Assert.Empty(Write(Ports([[]]).Circuit, Profile()).Diagnostics);
        Assert.Equal(RfPorts.NoiseCode, Assert.Single(Write(Ports([[]]).Circuit, Profile(noise: true)).Diagnostics).Code);
    }

    [Fact]
    public void LTspice_says_that_the_analysis_needs_ngspice()
    {
        var problem = Assert.Single(Write(Ports([[]]).Circuit, Profile(), new LTspiceDialect()).Diagnostics);
        Assert.True(problem.IsError);
        Assert.Contains("need ngspice", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Measurements_are_kept_for_ngspice_and_a_name_that_is_not_there_is_reported()
    {
        var (c, _) = Ports([], [("number", "2")]);
        var profile = Profile() with { Measurements = [new RangeMeasurement("worst", RangeStatistic.Max, "S11", 1e6), new ValueWhenMeasurement("cut", "dB(S21)", new Crossing("dB(S21)", -3, CrossingEdge.Fall))] };

        var artifact = Write(c, profile);
        Assert.Empty(artifact.Diagnostics);
        Assert.Contains(".meas SP worst MAX S11 FROM=1meg\n", artifact.Text, StringComparison.Ordinal);
        Assert.Contains(".meas SP cut FIND dB(S21) WHEN dB(S21)=-3 FALL=1\n", artifact.Text, StringComparison.Ordinal);

        foreach (var name in new[] { "S31", "V(a)", "NF" })
        {
            var problem = Assert.Single(Write(c, Profile() with { Measurements = [new RangeMeasurement("m", RangeStatistic.Max, name)] }).Diagnostics);
            Assert.Equal(NgspiceCodes.UnknownMeasureVector, problem.Code);
            Assert.Contains("S11, S21, S12, S22", problem.Message, StringComparison.Ordinal);
        }

        Assert.Empty(Write(c, Profile(noise: true) with { Measurements = [new RangeMeasurement("m", RangeStatistic.Max, "NF")] }).Diagnostics);
    }

    [Fact]
    public void A_new_port_has_the_first_free_number()
    {
        var (_, ports) = Ports([("number", "1")], [("number", "3")]);
        Assert.Equal("2", RfPorts.ValuesOfNew(ports[0].Definition, ports)["number"]);
        Assert.Equal("1", RfPorts.ValuesOfNew(ports[0].Definition, [])["number"]);
        Assert.Empty(RfPorts.ValuesOfNew(ComponentRef.Parse("melange-basic:voltage"), ports));
    }
}
