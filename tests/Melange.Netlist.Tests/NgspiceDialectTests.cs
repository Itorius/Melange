using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library;
using Melange.Library.Basic;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

/// <summary>What is different in ngspice; the netlists both simulators can run are compared in <see cref="LTspiceGoldenTests"/> and <see cref="BlockTests"/>.</summary>
public class NgspiceDialectTests
{
    private static readonly SimulationProfile Bias = new("Bias", new OperatingPoint());

    private static NetlistArtifact Write(Circuit circuit, SimulationProfile profile, string title = "Test") =>
        new NgspiceDialect().Write(new Elaborator(ComponentCatalog.Basic).Elaborate(circuit.Document(), profile, title).Document);

    private static Diagnostic Only(NetlistArtifact artifact) => Assert.Single(artifact.Diagnostics);

    /// <summary>V1 with this value on net "in", and a resistor to ground.</summary>
    private static Circuit Source(string value, string kind = "voltage", string name = "V1")
    {
        var c = new Circuit();
        c.Part(kind, name, 0, 0, ("value", value));
        c.Label("in", 0, 0);
        c.Part("ground", "G1", 0, 64);
        c.Part("resistor", "R1", 100, 0, ("value", "1k"));
        c.Label("in", 100, 0);
        c.Part("ground", "G2", 100, 64);
        return c;
    }

    private static string Line(NetlistArtifact artifact, string start) => Assert.Single(artifact.Text.Split('\n'), l => l.StartsWith(start, StringComparison.Ordinal));

    [Fact]
    public void Semiconductors_have_an_ammeter_at_every_pin()
    {
        var c = new Circuit();
        c.Part("voltage", "V1", -200, 0, ("value", "5"));
        c.Label("vcc", -200, 0);
        c.Part("ground", "G1", -200, 64);
        c.Part("npn", "Q1", 0, 0, ("model", "NPN"));
        c.Label("c1", 32, 0);
        c.Label("vcc", 0, 32);
        c.Part("ground", "G3", 32, 64);
        c.Part("pmos", "M2", 600, 0, ("model", "Mine"), ("l", "1u"), ("w", "10u"));
        c.Label("c1", 632, 64);
        c.Label("c1", 600, 32);
        c.Label("vcc", 632, 0);
        c.Part("diode", "D1", 800, 0);
        c.Label("vcc", 800, 0);
        c.Label("c1", 800, 64);
        c.Directive(".model Mine PMOS(VTO=-1)");

        var artifact = Write(c, Bias, "Semiconductors");

        Assert.Empty(artifact.Diagnostics);
        Golden.Verify("semiconductors-op", "ngspice.cir", artifact.Text);
    }

    [Fact]
    public void A_model_the_project_does_not_have_is_an_error_on_the_part()
    {
        var c = Source("1");
        var diode = c.Part("diode", "D1", 200, 0, ("model", "1N4148"));
        c.Label("in", 200, 0);
        c.Part("ground", "G3", 200, 64);

        var diagnostic = Only(Write(c, Bias));
        Assert.Equal(NgspiceCodes.MissingModel, diagnostic.Code);
        Assert.True(diagnostic.IsError);
        Assert.Equal([diode.Id], diagnostic.Objects);

        // The file may have it; ngspice knows.
        c.Directive(".include diodes.lib");
        Assert.Empty(Write(c, Bias).Diagnostics);
    }

    [Theory]
    [InlineData("PWL(0 0 +1u 1 +{t} 2 +1u 3)", "V1 in 0 PWL(0 0 1u 1 {1u+(t)} 2 {(1u+(t))+1u} 3)")]
    [InlineData("PWL(1m 0 +500u 1 +1m 0)", "V1 in 0 PWL(1m 0 1.5m 1 2.5m 0)")]
    [InlineData("PWL(0 0 1m 1)", "V1 in 0 PWL(0 0 1m 1)")]
    [InlineData("SINE(0 1 1k 0 0 90)", "V1 in 0 SINE(0 1 1k 0 0 90)")]
    public void Waveforms_mean_the_same_as_in_LTspice(string value, string line)
    {
        var artifact = Write(Source(value), Circuit.Tran);

        Assert.Empty(artifact.Diagnostics);
        Assert.Equal(line, Line(artifact, "V1 "));
    }

    [Theory]
    [InlineData("SINE(0 1 1k 0 0 0 5)")]
    [InlineData("PWL file=wave.txt")]
    [InlineData("PWL repeat for 5 (0 0 1m 1) endrepeat")]
    public void Waveforms_ngspice_does_not_have_are_errors(string value)
    {
        var artifact = Write(Source(value), Circuit.Tran);

        Assert.Equal(NgspiceCodes.UnsupportedWaveform, Only(artifact).Code);
        Assert.True(artifact.HasErrors);
        Assert.StartsWith("* V1 not written:", Line(artifact, "* V1"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("20m", true)]
    [InlineData("{rs}", true)]
    public void The_series_resistance_of_an_inductor_is_a_resistor_without_noise(string rser, bool isWritten)
    {
        var c = Source("1");
        c.Part("inductor", "L1", 200, 0, ("value", "1m"), ("rser", rser));
        c.Label("in", 200, 0);
        c.Part("ground", "G3", 200, 64);

        var artifact = Write(c, Bias);

        Assert.Empty(artifact.Diagnostics);
        Assert.Equal(isWritten ? "L1 in melange_rser_L1 1m" : "L1 in 0 1m", Line(artifact, "L1 "));
        Assert.Equal(isWritten, artifact.Text.Contains($"\nRmelange_rser_L1 melange_rser_L1 0 {rser} noisy=0\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_ammeters_for_what_is_saved_are_written()
    {
        var c = Source("1");
        c.Part("resistor", "R2", 200, 0, ("value", "1k"));
        c.Label("in", 200, 0);
        c.Part("ground", "G3", 200, 64);
        c.Directive(".save I(V1)");
        var profile = Bias with { Saves = ["V(in)", "V(in,0)"], Measurements = [new ValueAtMeasurement("i2", "I(R2)")] };

        var artifact = Write(c, profile);

        Assert.Empty(artifact.Diagnostics);
        Assert.Equal(".save v(in) i(v1) i(vmelange_i_r2)", Line(artifact, ".save"));
        Assert.DoesNotContain("Vmelange_i_R1 ", artifact.Text, StringComparison.Ordinal);
        Assert.Contains("\nVmelange_i_R2 in melange_i_R2 0\n", artifact.Text, StringComparison.Ordinal);
        Assert.Contains("\n* .save I(V1)\n", artifact.Text, StringComparison.Ordinal);
        Assert.Equal("* measured by Melange: .meas OP i2 FIND I(R2)", Line(artifact, "* measured"));
    }

    [Fact]
    public void Saves_can_have_wildcards_and_unknown_ones_are_warned()
    {
        var artifact = Write(Source("1"), Bias with { Saves = ["V(*)", "I(R?)", "V(nowhere)", "Ix(X1:a)"] });

        Assert.Equal(".save v(in) i(vmelange_i_r1)", Line(artifact, ".save"));
        Assert.Equal([NgspiceCodes.UnknownSave, NgspiceCodes.UnknownSave], artifact.Diagnostics.Select(d => d.Code));
        Assert.False(artifact.HasErrors);
    }

    [Fact]
    public void The_noise_input_gets_the_AC_value_ngspice_asks_for()
    {
        var noise = new SimulationProfile("Noise", new Noise("V(in)", "I1", AcSweepType.Octave, 5, new Frequency(10), new Frequency(1e3)));
        var artifact = Write(Source("1", "current", "I1"), noise);

        Assert.Empty(artifact.Diagnostics);
        Assert.Equal("I1 in 0 1 AC 1", Line(artifact, "I1 "));
        Assert.Equal(".noise V(in) I1 oct 5 10 1k 1", Line(artifact, ".noise"));
    }

    public static TheoryData<SimulationProfile, string> Unsupported => new()
    {
        { new("s", new Tran(new Time(1e-3), Startup: true)), NgspiceCodes.UnsupportedAnalysis },
        { new("s", Ac.List([new Frequency(1), new Frequency(7)])), NgspiceCodes.UnsupportedAnalysis },
        { new("s", Noise.List("V(in)", "V1", [new Frequency(1), new Frequency(7)])), NgspiceCodes.UnsupportedAnalysis },
        { new("s", new DcSweep("R1", 0, 1, 0.1)), NgspiceCodes.UnknownSweepSource },
        { new("s", new Noise("V(in)", "R1", AcSweepType.Decade, 5, new Frequency(1), new Frequency(10))), NgspiceCodes.UnknownNoiseSource },
        { new("s", new Noise("V(x)", "V1", AcSweepType.Decade, 5, new Frequency(1), new Frequency(10))), NgspiceCodes.UnknownNoiseOutput },
        { new("s", new TransferFunction("V(in)", "R1")), NgspiceCodes.UnknownTransferFunctionSource },
        { new("s", new TransferFunction("V(x)", "V1")), NgspiceCodes.UnknownTransferFunctionOutput },
        { new("s", new TransferFunction("I(R1)", "V1")), NgspiceCodes.UnknownTransferFunctionOutput },
        { Bias with { Sweeps = [ParameterSweep.Linear(SweepTargetKind.Source, "R1", 1, 2, 1)] }, NgspiceCodes.UnknownStepSource },
        { Bias with { Sweeps = [ParameterSweep.Linear(SweepTargetKind.Parameter, "a", 1, 1000, 1), ParameterSweep.Linear(SweepTargetKind.Parameter, "b", 1, 1000, 1)] }, NgspiceCodes.UnsupportedSweep },
    };

    [Theory]
    [MemberData(nameof(Unsupported), DisableDiscoveryEnumeration = true)]
    public void What_a_profile_cannot_do_is_an_error(SimulationProfile profile, string code)
    {
        var diagnostic = Only(Write(Source("1"), profile));
        Assert.Equal(code, diagnostic.Code);
        Assert.True(diagnostic.IsError);
    }

    [Theory]
    [InlineData(".tran 1m\n+ 2m", "* .tran 1m\n* + 2m", NgspiceCodes.DirectiveConflict, false)]
    [InlineData(".END", "* .END", NgspiceCodes.DirectiveConflict, false)]
    [InlineData(".step NPN mine(VAF) 50 100 25", "* .step NPN mine(VAF) 50 100 25", NgspiceCodes.UnsupportedSweep, true)]
    [InlineData(".meas op p param 1+2", "* .meas op p param 1+2", NgspiceCodes.UnsupportedDirective, false)]
    [InlineData(".options numdgt=7", ".options numdgt=7", NgspiceCodes.UnknownOption, false)]
    [InlineData(".control\nshell echo\n.endc", "* .control\n* shell echo\n* .endc", NgspiceCodes.RunsCommands, true)]
    [InlineData("* a note\n*# shell echo", "* * a note\n* *# shell echo", NgspiceCodes.RunsCommands, true)]
    [InlineData(".model p\n+ d_process (process_file=\"x\")", "* .model p\n* + d_process (process_file=\"x\")", NgspiceCodes.RunsCommands, true)]
    public void Directives_ngspice_must_not_or_cannot_run_are_reported(string text, string written, string code, bool isError)
    {
        var c = Source("1");
        var directive = c.Directive(text);

        var artifact = Write(c, Bias);

        var diagnostic = Only(artifact);
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(isError, diagnostic.IsError);
        Assert.Equal([directive.Id], diagnostic.Objects);
        Assert.Contains("\n" + written + "\n", artifact.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("5", "DC {melange_step_V1}")]
    [InlineData("{2*k}", "DC {melange_step_V1}")]
    [InlineData("SINE(1 2 1k)", "DC {melange_step_V1} SINE(1 2 1k)")]
    [InlineData("PWL(0 0 1m 1)", "DC {melange_step_V1} PWL(0 0 1m 1)")]
    public void A_swept_source_keeps_its_waveform(string value, string written)
    {
        var artifact = Write(Source(value), Bias with { Sweeps = [ParameterSweep.List(SweepTargetKind.Source, "v1", [1, 2])] });

        Assert.Empty(artifact.Diagnostics);
        Assert.Equal("V1 in 0 " + written, Line(artifact, "V1 "));
        Assert.Contains("\n* stepped by Melange: V1 1 2\n.param melange_step_V1=1\n.end", artifact.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Steps_on_the_sheet_come_after_the_ones_of_the_profile()
    {
        var c = Source("1");
        c.Directive(".step temp list 0 50\n.param k=2");

        var artifact = Write(c, Bias with { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "k", [3, 4])] });

        Assert.Empty(artifact.Diagnostics);
        Assert.EndsWith("\n* .step temp list 0 50\n.param k=2\n* stepped by Melange: k 3 4\n.param k=3\n* stepped by Melange: temp 0 50\n.temp 0\n.end\n", artifact.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".param g={table(x,0,1k,1,2k)}", ".param g={((1k)+((2k)-(1k))*min(max(((x)-(0))/((1)-(0)),0),1))}")]
    [InlineData(".param g={2*table(x+1,\n+ 0,max(1,2))}", ".param g={2*((max(1,2)))}")]
    [InlineData(".param g={mytable(x)}", ".param g={mytable(x)}")]
    [InlineData(".param g={table(x,1)}", ".param g={table(x,1)}")]
    public void Tables_in_parameters_are_written_out(string text, string written)
    {
        var c = Source("1");
        c.Directive(text);

        Assert.Equal(written, Line(Write(c, Bias), ".param g"));
    }

    [Fact]
    public void Measurements_on_the_sheet_are_taken_for_the_analysis_they_name()
    {
        var c = Source("1");
        c.Directive(".meas op a find V(in)\n.meas tran b max V(in)\n.meas c find I(V1)\n.options plotwinsize=0");

        var artifact = Write(c, Bias);

        Assert.Empty(artifact.Diagnostics);
        Assert.Equal(
            ["* measured by Melange: .meas OP a FIND V(in)", "* measured by Melange: .meas OP c FIND I(V1)"],
            artifact.Text.Split('\n').Where(l => l.StartsWith("* measured", StringComparison.Ordinal)));
    }

    [Fact]
    public void An_option_ngspice_does_not_have_is_warned_and_left_out()
    {
        var artifact = Write(Source("1"), Bias.WithOption("ptrantau", "1").WithOption("reltol", "1e-4").WithOption("plotwinsize", "0") with { CompressWaveforms = true });

        Assert.Equal(NgspiceCodes.UnknownOption, Only(artifact).Code);
        Assert.Equal(".options reltol=1e-4", Line(artifact, ".options"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parts_only_LTspice_can_run_are_errors(bool isEncrypted)
    {
        var special = new ComponentDefinition("lib", "part", isEncrypted ? "X" : "A", [new("1", default)], [], "{name} {nodes} BUF") { ModelPath = isEncrypted ? "/x/y.lib" : null };
        var origin = new Origin(Melange.Core.ObjectId.NewId(), Melange.Core.ObjectId.NewId());
        var document = new NetlistDocument("t", Bias) { Elements = [new("X1", "U7", special, ["0"], new Dictionary<string, string>(), origin)] };

        var diagnostic = Only(new NgspiceDialect().Write(document));

        Assert.Equal(NgspiceCodes.UnsupportedPart, diagnostic.Code);
        Assert.Contains("U7", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal([origin.Object], diagnostic.Objects);
    }

    [Fact]
    public void Every_built_in_part_can_be_written() =>
        Assert.All(BasicLibrary.All.Where(d => d.Kind == ComponentKind.Element), d => Assert.NotEmpty(d.TemplateFor(NgspiceDialect.DialectId).Names));

    [Fact]
    public void Added_lines_belong_to_the_part_they_are_for()
    {
        var c = Source("1");
        var artifact = Write(c, Bias);
        var lines = artifact.Text.Split('\n').ToList();

        Assert.Equal(artifact.SourceMap.OriginOfLine(lines.IndexOf("R1 melange_i_R1 0 1k") + 1), artifact.SourceMap.OriginOfLine(lines.IndexOf("Vmelange_i_R1 in melange_i_R1 0") + 1));
    }

    [Fact]
    public void Parts_the_simulator_cannot_run_are_told_before_a_run()
    {
        var (c, _, _, _) = Circuit.RcLowPass();
        var part = c.Part("voltage", "V9", 300, 0, ("value", "PWL file=wave.txt"));

        var problem = Assert.Single(DesignChecks.Run(c.RawDocument(), ComponentCatalog.Basic, dialect: new NgspiceDialect()).Diagnostics, d => d.Code == NgspiceCodes.UnsupportedWaveform);

        Assert.Equal([part.Id], problem.Objects);
        Assert.DoesNotContain(DesignChecks.Run(c.RawDocument(), ComponentCatalog.Basic, dialect: new Simulators.LTspice.LTspiceDialect()).Diagnostics, d => d.Code == NgspiceCodes.UnsupportedWaveform);
    }
}
