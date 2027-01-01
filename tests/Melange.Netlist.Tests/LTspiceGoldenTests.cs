using Melange.Analysis;
using Melange.Core.Units;
using Melange.Library;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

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

    /// <summary>Compares the netlists for LTspice and ngspice, neither of which may have anything to complain about.</summary>
    private static void Verify(string caseName, SchematicDocument schematic, SimulationProfile profile, string title)
    {
        Golden.Verify(caseName, "ltspice.net", Write(schematic, profile, title).Text);
        var ngspice = new NgspiceDialect().Write(Elaborator.Elaborate(schematic, profile, title).Document);
        Assert.Empty(ngspice.Diagnostics);
        Assert.Equal(".cir", ngspice.FileExtension);
        Golden.Verify(caseName, "ngspice.cir", ngspice.Text);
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
    public void Parasitics_of_passive_parts()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "1"));
        c.Part("resistor", "R1", 100, 0, ("value", "50"), ("lser", "5n"), ("cpar", "0.1p"));
        c.Part("inductor", "L1", 100, 64, ("value", "10u"), ("rser", "0.1"), ("rpar", "10k"), ("cpar", "3p"));
        c.Part("inductor", "L2", 100, 128, ("value", "10u"), ("rser", "0.1"));
        c.Part("capacitor", "C1", 100, 192, ("value", "1u"), ("rser", "{esr}"), ("lser", "1n"), ("rpar", "1M"), ("cpar", "2p"));
        c.Part("capacitor", "C2", 200, 192, ("value", "1u"), ("rser", "0"), ("rpar", "0"));
        c.Part("ground", "G1", 0, 64);
        c.Part("ground", "G2", 100, 256);
        c.Part("ground", "G3", 200, 256);
        c.Wire(0, 0, 100, 0);
        c.Wire(100, 192, 200, 192);
        c.Label("in", 0, 0);
        c.Label("a", 100, 64);
        c.Label("b", 100, 128);
        c.Label("out", 100, 192);
        c.Directive(".param esr=10m\nK1 L1 L2 0.5");

        Verify("parasitics", c.Document(), new SimulationProfile("Bias", new OperatingPoint()), "Parasitics");
    }

    [Fact]
    public void Rc_low_pass_transient()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = new SimulationProfile("Transient", new Tran(new Time(5e-3), new Time(1e-6))) { Saves = ["V(out)", "V(in)"] };

        Verify("rc-lowpass-tran", circuit.Document(), profile, "RC low-pass");
    }

    [Fact]
    public void Rc_low_pass_ac()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = new SimulationProfile("Bode", new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(1e6)));

        Verify("rc-lowpass-ac", circuit.Document(), profile, "RC low-pass");
    }

    [Fact]
    public void Divider_with_sweeps_and_measurements()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "10"));
        c.Part("resistor", "R1", 100, 0, ("value", "1k"));
        c.Part("resistor", "R2", 100, 64, ("value", "{Rload}"));
        c.Part("ground", "G1", 0, 64);
        c.Part("ground", "G2", 100, 128);
        c.Wire(0, 0, 100, 0);
        c.Label("in", 0, 0);
        c.Label("out", 100, 64);
        c.Directive(".param Rload=2k");
        var profile = new SimulationProfile("Load sweep", new OperatingPoint())
        {
            Sweeps =
            [
                ParameterSweep.List(SweepTargetKind.Parameter, "Rload", [1e3, 2.2e3, 4.7e3]),
                ParameterSweep.Linear(SweepTargetKind.Source, "V1", 5, 15, 5),
                ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "unused", SweepSpacing.Decade, 1, 100, 2),
            ],
            Measurements = [new ValueAtMeasurement("vout", "V(out)"), new ValueAtMeasurement("iload", "I(R2)")],
        };

        Golden.Verify("divider-stepped", "ltspice.net", Write(c.Document(), profile, "Stepped divider").Text);
        var ngspice = new NgspiceDialect().Write(new Elaborator(ComponentCatalog.Basic).Elaborate(c.Document(), profile, "Stepped divider").Document);
        Assert.Empty(ngspice.Diagnostics);
        Golden.Verify("divider-stepped", "ngspice.cir", ngspice.Text);
    }

    /// <summary>LTspice refuses a <c>.step</c> with one value, and a second definition of a parameter or of the temperature.</summary>
    [Theory]
    [InlineData(".param Rload=2k", ".param Rload=3k")]
    [InlineData(".param a=1, rload = {2*a} b=2 ; the load", ".param a=1, rload = 3k b=2 ; the load")]
    [InlineData(".param a=1 ; one\n+ Rload=2k", ".param a=1 ; one\n+ Rload=3k")]
    [InlineData(".subckt x a b\n.param Rload=1\n.ends\n.param Rload=2k", ".subckt x a b\n.param Rload=1\n.ends\n.param Rload=3k")]
    [InlineData(".param other=1", ".param other=1\n.param Rload=3k")]
    public void A_parameter_sweep_with_one_value_sets_the_parameter(string directive, string written)
    {
        var c = Loaded("10");
        c.Directive(directive);
        ParameterSweep[] sweeps =
        [
            ParameterSweep.List(SweepTargetKind.Parameter, "Rload", [3e3]),
            ParameterSweep.Linear(SweepTargetKind.Parameter, "Rload", 3e3, 3e3, 1),
            ParameterSweep.Logarithmic(SweepTargetKind.Parameter, "Rload", SweepSpacing.Decade, 3e3, 3e3, 5),
        ];

        Assert.All(sweeps, sweep =>
        {
            var artifact = Dialect.Write(Elaborator.Elaborate(c.Document(), new SimulationProfile("s", new OperatingPoint()) { Sweeps = [sweep] }, "t").Document);

            Assert.Empty(artifact.Diagnostics);
            Assert.DoesNotContain(".step", artifact.Text, StringComparison.Ordinal);
            Assert.EndsWith($"\n{written}\n.end\n", artifact.Text, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("10", "\nV1 in 0 5\n")]
    [InlineData("PULSE(0 1 0 1n 1n 5m 10m)", "\nV1 in 0 DC 5 PULSE(0 1 0 1n 1n 5m 10m)\n")]
    public void A_source_sweep_with_one_value_sets_the_source_next_to_other_sweeps(string value, string written)
    {
        var c = Loaded(value);
        var profile = new SimulationProfile("s", new OperatingPoint())
        {
            Sweeps = [ParameterSweep.List(SweepTargetKind.Source, "V1", [5]), ParameterSweep.List(SweepTargetKind.Parameter, "Rload", [1e3, 2e3])],
        };

        var text = Dialect.Write(Elaborator.Elaborate(c.Document(), profile, "t").Document).Text;

        Assert.Contains(written, text, StringComparison.Ordinal);
        Assert.Equal([".step param Rload list 1k 2k"], text.Split('\n').Where(l => l.StartsWith(".step", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(null, false, "\n.temp 85\n.end\n")]
    [InlineData(".temp 40 ; warm", false, "\n.temp 85 ; warm\n.end\n")]
    [InlineData(".options reltol=1m temp=40", false, "\n.options reltol=1m temp=85\n.end\n")]
    [InlineData(null, true, "\n.options temp=85\n.end\n")]
    public void A_temperature_sweep_with_one_value_sets_the_temperature(string? directive, bool hasOption, string end)
    {
        var c = Loaded("10");
        if (directive is not null)
        {
            c.Directive(directive);
        }

        var profile = new SimulationProfile("s", new OperatingPoint()) { Sweeps = [ParameterSweep.List(SweepTargetKind.Source, "temp", [85])] };

        var text = Dialect.Write(Elaborator.Elaborate(c.Document(), hasOption ? profile.WithOption("temp", "40") : profile, "t").Document).Text;

        Assert.EndsWith(end, text, StringComparison.Ordinal);
        Assert.DoesNotContain(".step", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sweep_that_stops_before_its_second_value_stays()
    {
        // LTspice runs the stop value too.
        var profile = new SimulationProfile("s", new OperatingPoint()) { Sweeps = [ParameterSweep.Linear(SweepTargetKind.Parameter, "Rload", 3e3, 4e3, 5e3)] };

        Assert.Contains("\n.step param Rload 3k 4k 5k\n", Dialect.Write(Elaborator.Elaborate(Loaded("10").Document(), profile, "t").Document).Text, StringComparison.Ordinal);
    }

    /// <summary>V1 in-0 and R1 {Rload} in-0.</summary>
    private static Circuit Loaded(string source)
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", source));
        c.Part("resistor", "R1", 100, 0, ("value", "{Rload}"));
        c.Part("ground", "G1", 0, 64);
        c.Part("ground", "G2", 100, 64);
        c.Wire(0, 0, 100, 0);
        c.Label("in", 0, 0);
        return c;
    }

    [Fact]
    public void A_swept_source_that_is_not_in_the_circuit_is_an_error()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = Circuit.Tran with { Sweeps = [ParameterSweep.Linear(SweepTargetKind.Source, "V9", 1, 2, 1)] };

        var artifact = Dialect.Write(Elaborator.Elaborate(circuit.Document(), profile, "RC").Document);

        Assert.Contains(artifact.Diagnostics, d => d.Code == LTspiceDialect.UnknownStepSourceCode && d.IsError);
    }

    [Fact]
    public void A_measurement_of_an_unknown_net_is_a_warning_and_is_written_as_typed()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = Circuit.Tran with { Measurements = [new RangeMeasurement("vmax", RangeStatistic.Max, "V(nowhere)")] };

        var artifact = Dialect.Write(Elaborator.Elaborate(circuit.Document(), profile, "RC").Document);

        Assert.Contains(artifact.Diagnostics, d => d.Code == LTspiceDialect.UnknownMeasureVectorCode && !d.IsError);
        Assert.Contains(".meas TRAN vmax MAX V(nowhere)\n", artifact.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rc_low_pass_transient_measurements()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = new SimulationProfile("Transient", new Tran(new Time(10e-3)))
        {
            Measurements =
            [
                new RangeMeasurement("vavg", RangeStatistic.Average, "V(out)", 1e-3, 5e-3),
                new RangeMeasurement("vpp", RangeStatistic.PeakToPeak, "V(out)"),
                new RangeMeasurement("vrms", RangeStatistic.Rms, "V(out)", From: 1e-3),
                new RangeMeasurement("vmin", RangeStatistic.Min, "V(out)", To: 2e-3),
                new RangeMeasurement("vmax", RangeStatistic.Max, "V(out)"),
                new RangeMeasurement("charge", RangeStatistic.Integral, "I(R1)"),
                new ValueAtMeasurement("v1ms", "V(out)", 1e-3),
                new ValueWhenMeasurement("vhalf", "V(in)", new Crossing("V(out)", 0.5, CrossingEdge.Rise)),
                new ValueWhenMeasurement("vlast", "V(out)", new Crossing("V(in)", 0.5, CrossingEdge.Fall, Occurrence: null)),
                new IntervalMeasurement("trise", new Crossing("V(out)", 0.1, CrossingEdge.Rise), new Crossing("V(out)", 0.9, CrossingEdge.Rise)),
                new IntervalMeasurement("tcross", new Crossing("V(in)", 0.5, CrossingEdge.Cross, 2), new Crossing("V(out)", 0.5, CrossingEdge.Cross, 2)),
            ],
        };

        Verify("rc-lowpass-tran-meas", circuit.Document(), profile, "RC low-pass");
    }

    [Fact]
    public void Divider_operating_point()
    {
        Verify("divider-op", Divider().Document(), new SimulationProfile("Bias", new OperatingPoint()), "Resistor divider");
    }

    [Fact]
    public void Divider_dc_sweep()
    {
        var profile = new SimulationProfile("Sweep", new DcSweep("V1", 0, 10, 0.5)) { CompressWaveforms = true };

        Verify("divider-dc", Divider().Document(), profile, "Resistor divider");
    }

    [Fact]
    public void Rlc_with_pulse_source()
    {
        var profile = new SimulationProfile("Ring", new Tran(new Time(200e-6), Start: new Time(0), MaxStep: new Time(100e-9), UseInitialConditions: true))
            .WithOption("reltol", "1e-4");

        Verify("rlc-pulse", Rlc().Document(), profile, "Series RLC");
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

    private static NetlistArtifact WriteAllowingProblems(SchematicDocument schematic, SimulationProfile profile) =>
        Dialect.Write(Elaborator.Elaborate(schematic, profile, "t").Document);

    [Fact]
    public void Dc_sweep_source_is_resolved_by_designator()
    {
        var c = new Circuit();
        c.Part("voltage", "in", 0, 0, ("value", "1"));
        c.Part("resistor", "R1", 0, 0, ("value", "1k"));
        c.Part("ground", "G", 0, 64);

        var artifact = WriteAllowingProblems(c.Document(), new SimulationProfile("s", new DcSweep("in", 0, 1, 0.1)));

        Assert.Contains("\n.dc Vin 0 1 100m\n", artifact.Text, StringComparison.Ordinal);
        Assert.Empty(artifact.Diagnostics);
    }

    [Theory]
    [InlineData("temp")]
    [InlineData("TEMP")]
    public void Dc_sweep_can_be_of_the_temperature(string source)
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();

        var artifact = WriteAllowingProblems(circuit.Document(), new SimulationProfile("s", new DcSweep(source, -55, 125, 1)));

        Assert.Contains($"\n.dc {source} -55 125 1\n", artifact.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(artifact.Diagnostics, d => d.IsError);
    }

    [Theory]
    [InlineData("V9")]
    [InlineData("R1")]
    public void Dc_sweep_of_something_that_is_not_a_source_is_an_error(string source)
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();

        var artifact = WriteAllowingProblems(circuit.Document(), new SimulationProfile("s", new DcSweep(source, 0, 1, 0.1)));

        Assert.Contains(artifact.Diagnostics, d => d.Code == LTspiceDialect.UnknownSweepSourceCode);
    }

    [Fact]
    public void Saves_are_mapped_to_netlist_names_and_unknown_ones_warned()
    {
        var c = new Circuit();
        c.Part("resistor", "R-load", 0, 0, ("value", "1k"));
        c.Part("ground", "G", 0, 64);
        c.Label("v+", 0, 0);
        var profile = Circuit.Tran with { Saves = ["V(v+)", "I(R-load)", "V(nowhere)", "V(*)"] };

        var artifact = WriteAllowingProblems(c.Document(), profile);

        Assert.Contains("\n.save V(v_) I(R_load) V(nowhere) V(*)\n", artifact.Text, StringComparison.Ordinal);
        Assert.Equal(LTspiceDialect.UnknownSaveCode, Assert.Single(artifact.Diagnostics, d => d.Code.StartsWith("ltspice", StringComparison.Ordinal)).Code);
    }

    [Fact]
    public void Value_errors_are_not_repeated_and_failed_elements_are_marked()
    {
        var c = new Circuit();
        c.Part("resistor", "R1", 0, 0, ("value", "abc"));
        c.Part("ground", "G", 0, 64);
        c.Part("ground", "G2", 0, 0);
        var elaborated = Elaborator.Elaborate(c.Document(), Circuit.Tran, "t");

        var artifact = Dialect.Write(elaborated.Document);

        Assert.Contains(elaborated.Diagnostics, d => d.Code == LibraryCodes.InvalidParameter);
        Assert.DoesNotContain(artifact.Diagnostics, d => d.Code == LibraryCodes.InvalidParameter);
        Assert.True(artifact.HasErrors);
        Assert.Contains("* R1 not written:", artifact.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".tran 1m")]
    [InlineData(".END")]
    [InlineData(".options plotwinsize=10")]
    public void Directives_that_clash_with_the_profile_are_warned(string text)
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var directive = circuit.Directive(text);

        var artifact = WriteAllowingProblems(circuit.Document(), Circuit.Tran);

        Assert.Contains(artifact.Diagnostics, d => d.Code == LTspiceDialect.DirectiveConflictCode && d.Objects.SequenceEqual([directive.Id]));
    }

    [Fact]
    public void Plotwinsize_option_is_kept_when_compression_is_allowed()
    {
        var (circuit, _, _, _) = Circuit.RcLowPass();
        var profile = Circuit.Tran.WithOption("plotwinsize", "1000") with { CompressWaveforms = true };

        var text = WriteAllowingProblems(circuit.Document(), profile).Text;

        Assert.Contains("\n.options plotwinsize=1000\n", text, StringComparison.Ordinal);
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

    /// <summary>
    /// Every semiconductor of melange-basic once: an NPN, a PNP, an NMOS and a PMOS share the input, the PNP and
    /// the MOSFETs drive "out", and a diode feeds the NPN's collector from the supply.
    /// </summary>
    [Fact]
    public void Divider_noise()
    {
        var profile = new SimulationProfile("Noise", new Noise("V(OUT)", "v1", AcSweepType.Decade, 20, new Frequency(10), new Frequency(100e3)))
        {
            Measurements = [new RangeMeasurement("total", RangeStatistic.Integral, "V(onoise)"), new RangeMeasurement("part", RangeStatistic.Integral, "V(r1)")],
        };
        Verify("divider-noise", Divider().Document(), profile, "Divider noise");
    }

    [Fact]
    public void Divider_transfer_function() =>
        Verify("divider-transfer-function", Divider().Document(), new SimulationProfile("Gain", new TransferFunction("V(OUT)", "v1")) { Saves = ["V(out)"] }, "Divider transfer function");

    [Theory]
    [InlineData("V(nowhere)", "V1", LTspiceDialect.UnknownTransferFunctionOutputCode)]
    [InlineData("I(R1)", "V1", LTspiceDialect.UnknownTransferFunctionOutputCode)]
    [InlineData("V(out)", "R1", LTspiceDialect.UnknownTransferFunctionSourceCode)]
    public void A_transfer_function_that_names_nothing_is_an_error(string output, string source, string code)
    {
        var profile = new SimulationProfile("Gain", new TransferFunction(output, source));
        var diagnostic = Assert.Single(Dialect.Write(Elaborator.Elaborate(Divider().Document(), profile, "Gain").Document).Diagnostics);
        Assert.Equal((code, true), (diagnostic.Code, diagnostic.IsError));
    }

    [Theory]
    [InlineData("V(nowhere)", "V1", "V(onoise)", LTspiceDialect.UnknownNoiseOutputCode, true)]
    [InlineData("V(out)", "R1", "V(onoise)", LTspiceDialect.UnknownNoiseSourceCode, true)]
    [InlineData("V(out)", "V9", "V(onoise)", LTspiceDialect.UnknownNoiseSourceCode, true)]
    [InlineData("V(out)", "V1", "V(out)", LTspiceDialect.UnknownMeasureVectorCode, false)]
    public void Noise_settings_that_name_nothing_are_reported(string output, string source, string measured, string code, bool isError)
    {
        var profile = new SimulationProfile("Noise", new Noise(output, source, AcSweepType.Decade, 20, new Frequency(10), new Frequency(100e3)))
        {
            Measurements = [new RangeMeasurement("total", RangeStatistic.Integral, measured)],
        };
        var diagnostic = Assert.Single(Dialect.Write(Elaborator.Elaborate(Divider().Document(), profile, "Noise").Document).Diagnostics);
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(isError, diagnostic.IsError);
    }

    private static Circuit Semiconductors()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", -200, 0, ("value", "5"));
        c.Label("vcc", -200, 0);
        c.Part("ground", "G1", -200, 64);
        c.Part("voltage", "V2", -400, 0, ("value", "2.5"));
        c.Label("in", -400, 0);
        c.Part("ground", "G2", -400, 64);

        c.Part("npn", "Q1", 0, 0, ("model", "2N3904"));
        c.Label("c1", 32, 0);
        c.Label("in", 0, 32);
        c.Part("ground", "G3", 32, 64);

        c.Part("pnp", "Q2", 200, 0, ("model", "2N3906"), ("area", "2"));
        c.Label("out", 232, 64);
        c.Label("in", 200, 32);
        c.Label("vcc", 232, 0);

        c.Part("nmos", "M1", 400, 0, ("model", "NMOS"));
        c.Label("out", 432, 0);
        c.Label("in", 400, 32);
        c.Part("ground", "G4", 432, 64);

        c.Part("pmos", "M2", 600, 0, ("model", "PMOS"), ("l", "1u"), ("w", "10u"));
        c.Label("out", 632, 64);
        c.Label("in", 600, 32);
        c.Label("vcc", 632, 0);

        c.Part("diode", "D1", 800, 0, ("model", "1N4148"));
        c.Label("vcc", 800, 0);
        c.Label("c1", 800, 64);

        c.Directive(".model 1N4148 D(Is=2.52n Rs=.568 N=1.752)");
        return c;
    }

    [Fact]
    public void Diodes_transistors_and_mosfets()
    {
        Golden.Verify("semiconductors-op", "ltspice.net", Write(Semiconductors().Document(), new SimulationProfile("Bias", new OperatingPoint()), "Semiconductors").Text);
    }

    /// <summary>The lines about models in the netlist of a source with diodes of these models, with a directive on the sheet.</summary>
    private static string[] ModelLines(string directive, params string[] diodes)
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "1"));
        c.Label("a", 0, 0);
        c.Part("ground", "G1", 0, 64);
        foreach (var (i, model) in diodes.Index())
        {
            c.Part("diode", $"D{i}", 100 * (i + 1), 0, ("model", model));
            c.Label("a", 100 * (i + 1), 0);
            c.Part("ground", $"G{i + 2}", 100 * (i + 1), 64);
        }

        c.Directive(directive);
        var text = Write(c.Document(), new SimulationProfile("Bias", new OperatingPoint()), "Models").Text;
        return [.. text.Split('\n').Where(l => l.StartsWith(".lib", StringComparison.Ordinal) || l.StartsWith(".model", StringComparison.Ordinal))];
    }

    [Fact]
    public void Models_the_sheet_does_not_define_are_loaded()
    {
        const string Own = ".model Mine D(Is=1n)";

        Assert.Equal([".lib standard.dio", Own], ModelLines(Own, "1N4148"));
        Assert.Equal([".lib standard.dio", Own], ModelLines(Own, "1N4148", "Mine", "1N914"));
        Assert.Equal([".model D D", Own], ModelLines(Own, "D"));

        // LTspice refuses a model with two definitions, so the user's own stay the only ones.
        Assert.Equal([Own], ModelLines(Own, "mine"));
        Assert.Equal([".model D D(Is=1n)"], ModelLines(".model D D(Is=1n)", "D"));
    }

    [Fact]
    public void Semiconductors_use_their_default_models()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "1"));
        c.Label("a", 0, 0);
        c.Part("ground", "G1", 0, 64);
        c.Part("diode", "D1", 100, 0);
        c.Label("a", 100, 0);
        c.Part("ground", "G2", 100, 64);

        var text = Write(c.Document(), new SimulationProfile("Bias", new OperatingPoint()), "Defaults").Text;

        Assert.Contains("D1 a 0 D", text, StringComparison.Ordinal);
    }
}
