using Melange.Analysis;
using Melange.Core.Units;
using Melange.Library;
using Melange.Schematic;
using Melange.Simulators.LTspice;

namespace Melange.Netlist.Tests;

public class LTspiceGoldenTests
{
    private static readonly Elaborator Elaborator = new(ComponentCatalog.Basic);
    private static readonly LTspiceDialect Dialect = new();

    private static NetlistArtifact Write(SchematicDocument schematic, SimulationProfile profile, string title)
    {
        var elaborated = Elaborator.Elaborate(schematic, profile, title);
        Assert.Empty(elaborated.Diagnostics);

        var artifact = Dialect.Write(elaborated.Document);
        Assert.Empty(artifact.Diagnostics);
        Assert.Equal(".net", artifact.FileExtension);
        return artifact;
    }

    /// <summary>V1 (in to 0), R1 (in to out), R2 (out to 0).</summary>
    private static Circuit Divider()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "10"));
        c.Part("resistor", "R1", 100, 0, ("value", "1k"));
        c.Part("resistor", "R2", 100, 64, ("value", "2k"));
        c.Part("ground", "G1", 0, 64);
        c.Part("ground", "G2", 100, 128);
        c.Wire(0, 0, 100, 0);
        c.Label("in", 0, 0);
        c.Label("out", 100, 64);
        return c;
    }

    /// <summary>Series RLC driven by a pulse: V1 (in to 0), R1 (in to a), L1 (a to out), C1 (out to 0).</summary>
    private static Circuit Rlc()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "PULSE(0 5 0 10n 10n 50u 100u)"));
        c.Part("resistor", "R1", 100, 0, ("value", "10"));
        c.Part("inductor", "L1", 100, 64, ("value", "100u"), ("rser", "0"));
        c.Part("capacitor", "C1", 100, 128, ("value", "1u"), ("ic", "0"));
        c.Part("ground", "G1", 0, 64);
        c.Part("ground", "G2", 100, 192);
        c.Wire(0, 0, 100, 0);
        c.Label("in", 0, 0);
        c.Label("out", 100, 128);
        return c;
    }

    [Fact]
    public void Rc_low_pass_transient()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = new SimulationProfile("Transient", new Tran(new Time(5e-3), new Time(1e-6))) { Saves = ["V(out)", "V(in)"] };

        Golden.Verify("rc-lowpass-tran", "ltspice.net", Write(circuit.Document(), profile, "RC low-pass").Text);
    }

    [Fact]
    public void Rc_low_pass_ac()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = new SimulationProfile("Bode", new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(1e6)));

        Golden.Verify("rc-lowpass-ac", "ltspice.net", Write(circuit.Document(), profile, "RC low-pass").Text);
    }

    [Fact]
    public void Divider_operating_point()
    {
        Golden.Verify("divider-op", "ltspice.net", Write(Divider().Document(), new SimulationProfile("Bias", new OperatingPoint()), "Resistor divider").Text);
    }

    [Fact]
    public void Divider_dc_sweep()
    {
        var profile = new SimulationProfile("Sweep", new DcSweep("V1", 0, 10, 0.5)) { CompressWaveforms = true };

        Golden.Verify("divider-dc", "ltspice.net", Write(Divider().Document(), profile, "Resistor divider").Text);
    }

    [Fact]
    public void Rlc_with_pulse_source()
    {
        var profile = new SimulationProfile("Ring", new Tran(new Time(200e-6), Start: new Time(0), MaxStep: new Time(100e-9), UseInitialConditions: true))
            .WithOption("reltol", "1e-4");

        Golden.Verify("rlc-pulse", "ltspice.net", Write(Rlc().Document(), profile, "Series RLC").Text);
    }

    [Fact]
    public void Source_map_has_a_line_for_every_element_and_directive()
    {
        var (circuit, v1, r1, c1) = Circuit.RcLowPass();
        var directive = circuit.Directive(".param R=1k\n.param C=1u");
        var artifact = Write(circuit.Document(), Circuit.Tran, "rc");
        var lines = artifact.Text.Split('\n');

        Assert.Equal(lines.Length - 1, artifact.SourceMap.Lines.Length); // the text ends with a newline
        Assert.Null(artifact.SourceMap.OriginOfLine(1)); // title
        foreach (var component in new[] { v1, r1, c1 })
        {
            var line = Enumerable.Range(1, artifact.SourceMap.Lines.Length).Single(n => artifact.SourceMap.OriginOfLine(n)?.Object == component.Id);
            Assert.StartsWith(component.Designator + " ", lines[line - 1], StringComparison.Ordinal);
        }

        Assert.Equal(2, artifact.SourceMap.Lines.Count(o => o?.Object == directive.Id));
    }

    [Fact]
    public void Title_is_kept_on_one_line()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();

        var text = Write(circuit.Document(), Circuit.Tran, "two\nlines").Text;

        Assert.StartsWith("* two lines\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Profile_plotwinsize_option_is_replaced_by_the_compression_setting()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = Circuit.Tran.WithOption("plotwinsize", "300");

        var elaborated = Elaborator.Elaborate(circuit.Document(), profile, "rc");
        var text = Dialect.Write(elaborated.Document).Text;

        Assert.Single(text.Split('\n'), l => l.Contains("plotwinsize", StringComparison.Ordinal));
        Assert.Contains(".options plotwinsize=0\n", text, StringComparison.Ordinal);
    }
}
