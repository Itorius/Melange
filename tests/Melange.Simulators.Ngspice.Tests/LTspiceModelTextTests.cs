namespace Melange.Simulators.Ngspice.Tests;

/// <summary>LTspice's models written for ngspice. The models are made for these tests; no vendor files.</summary>
public class LTspiceModelTextTests
{
    private static string[] Lines(params string[] statements)
    {
        var model = LTspiceModelText.Write($".subckt Part a b c d\n{string.Join('\n', statements)}\n.ends\n");
        Assert.Null(model.Problem);
        return Assert.Single(model.Blocks).Text.Split('\n')[1..^1];
    }

    private static string Problem(params string[] statements)
    {
        var model = LTspiceModelText.Write($".subckt Part a b c d\n{string.Join('\n', statements)}\n.ends\n");
        Assert.Empty(model.Blocks);
        return model.Problem!;
    }

    [Theory]
    [InlineData("R1 a b 1k", "R1 a b 1k")]
    [InlineData("R1 a b 1k noiseless ; a comment", "R1 a b 1k noisy=0")]
    [InlineData("R1 a b 1k tc = 1m, 2u", "R1 a b 1k tc1=1m tc2=2u")]
    [InlineData("R1 a b R=1k+V(c)", "R1 a b r={1k+V(c)}")]
    [InlineData("C1 a b 1µ", "C1 a b 1u")]
    [InlineData("Q1 a b c QX 2", "Q1 a b c QX 2", ".model QX NPN(Bf=100)")]
    [InlineData("E1 a b c d 10", "E1 a b c d 10")]
    [InlineData("G1 a b (c,d) 1m", "G1 a b c d 1m")]
    [InlineData("E1 (a b) (c d) 2", "E1 a b c d 2")]
    [InlineData(".param x table(1,0,0,2,2)\nR1 a b {x}", ".param x={(((0))+(((2))-((0)))*min(max((((1))-((0)))/(((2))-((0))),0),1))}")]
    [InlineData("G1 a b c d 1m vto=1", "G1 a b c d 1m")]
    [InlineData("X1 a b Inner params: r=2k", "X1 a b Inner r=2k")]
    [InlineData("V1 a b PULSE(0 1 0 1n 1n 1u 2u)", "V1 a b PULSE(0 1 0 1n 1n 1u 2u)")]
    [InlineData("L1 a b 1u ic=0", "L1 a b 1u ic=0")]
    [InlineData("R1 a b 1k tc = 1m 2u 0 0", "R1 a b 1k tc1=1m tc2=2u")]
    public void Parts_ngspice_has_stay(string statement, string written, params string[] more) => Assert.Equal(written, Lines([statement, .. more])[0]);

    [Fact]
    public void Extra_parameters_become_parts()
    {
        Assert.Equal(["Rmelange_rpar_C1 a b 1Meg noisy=0", "Rmelange_rser_C1 a melange_rser_C1 10 noisy=0", "C1 melange_rser_C1 b 1u"], Lines("C1 a b 1u Rser=10 Rpar=1Meg"));
        Assert.Equal(["Cmelange_cpar_L1 a b 1p", "Rmelange_rser_L1 melange_rser_L1 b 1 noisy=0", "L1 a melange_rser_L1 1m"], Lines("L1 a b 1m Rser=1 Cpar=1p"));
        Assert.Equal(["Rmelange_rser_V1 a melange_rser_V1 5 noisy=0", "V1 melange_rser_V1 b 3"], Lines("V1 a b 3 Rser=5"));
    }

    [Theory]
    [InlineData("if(V(a)>1,2,3)", "((V(a)>1)?(2):(3))")]
    [InlineData("u(V(a))", "((V(a))>0?1:0)")]
    [InlineData("limit(V(a),0,1)", "min(max((V(a)),min((0),(1))),max((0),(1)))")]
    [InlineData("arctan(V(a,b))*temp", "atan(V(a,b))*temper")]
    [InlineData("I(V1)+Ib(Q1)", "I(V1)+I(Vmelange_i1_Q1)")]
    [InlineData("ln(V(a))**2", "ln(V(a))**2")]
    public void Expressions_mean_the_same(string expression, string written) =>
        Assert.Contains("B1 c d I=" + written, Lines("B1 c d I=" + expression, "V1 a b 0", "Q1 a b c QX", ".model QX NPN()"));

    [Fact]
    public void A_functions_own_name_hides_that_of_LTspice() =>
        Assert.Equal([".func limit(x) {x*2}", "B1 a b V=limit(V(c))"], Lines(".func limit(x) {x*2}", "B1 a b V=limit(V(c))"));

    [Fact]
    public void Constants_are_numbers_and_what_nothing_defines_comes_from_the_part()
    {
        Assert.Equal(["C1 a b {1/(2*3.141592653589793*1k)}"], Lines("C1 a b {1/(2*pi*1k)}"));

        var model = LTspiceModelText.Write(".subckt Part a b x=1\n.func f(y) {y*x}\nR1 a b {f(r1)}\n.ends\n");
        Assert.Equal(["r1"], model.Needed);
        Assert.Equal(".subckt Part a b params: x=1 r1=0", Assert.Single(model.Blocks).Text.Split('\n')[0]);
    }

    [Fact]
    public void A_power_MOSFET_has_only_what_its_model_names()
    {
        Assert.Equal(".model MX VDMOS(vto=2 cgs=1n cgdmin=0 cgdmax=0 cjo=0 ksubthres=0.003)", Lines(".model MX VDMOS(Vto=2 Cgso=1n)")[0]);
        Assert.Equal(".model MX VDMOS(vto=2 cgs=1n cgdmin=0 cgdmax=0 cjo=0 ksubthres=0.03)", Assert.Single(LTspiceModelText.Write(".model MX VDMOS(Vto=2 Cgso=1n)\n").Blocks).Text);
        Assert.Equal(".model MX VDMOS(cgs=1n cgdmin=1p cgdmax=2p cjo=3p ksubthres=.1)", Lines(".model MX VDMOS(cgs=1n cgdmin=1p cgdmax=2p cjo=3p ksubthres=.1)")[0]);
    }

    [Fact]
    public void A_small_MOSFET_has_its_resistances_as_parts_of_their_own()
    {
        var lines = Lines("M1 d g s s MX m=2 temp=27", ".model MX VDMOS(Vto=.3 kp=100m is=0 rd=10 rds=1Meg subthres=100u)");
        Assert.Contains("Rmelange_M1_rd d melange_M1_rd {5}", lines);
        Assert.Contains("Rmelange_M1_rds d s {500000}", lines);
        Assert.Contains("/0.04288", Assert.Single(lines, l => l.StartsWith("Bmelange_M1 melange_M1_rd s I=", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.DoesNotContain(lines, l => l.Contains("temper", StringComparison.Ordinal));
    }

    [Fact]
    public void Models_of_one_name_for_different_parts_get_names_of_their_own() =>
        Assert.Equal(["Q1 a b c N", "M1 a b c c N_melange_M", ".model N NPN(bf=100)", ".model N_melange_M NMOS(vto=1)"], Lines("Q1 a b c N", "M1 a b c c N", ".model N NPN(Bf=100)", ".model N NMOS(Vto=1)"));

    [Fact]
    public void Initial_voltages_and_couplings_are_as_ngspice_wants_them()
    {
        Assert.Equal(["C1 a 0 1u ic=2", ".ic V(a)=2"], Lines("C1 a 0 1u ic=2"));
        Assert.Equal(["K1_0_1 L1 L2 .9", "K1_0_2 L1 L3 .9", "K1_1_2 L2 L3 .9"], Lines("K1 L1 L2 L3 .9"));
    }

    [Fact]
    public void A_name_with_a_dot_works_with_parameters()
    {
        var model = LTspiceModelText.Write(".subckt 1.2a a b x=1\nR1 a b {x}\n.ends\n");
        Assert.Equal(".subckt 1.2a a b\nX1 a b melange_1_2e_2a\n.ends\n.subckt melange_1_2e_2a a b params: x=1\nR1 a b {x}\n.ends", Assert.Single(model.Blocks).Text);
    }

    [Fact]
    public void A_part_can_set_what_is_a_constant_otherwise()
    {
        var model = LTspiceModelText.Write(".subckt Part a b\nR1 a b {q}\n.ends\n");
        Assert.Empty(model.Needed);
        Assert.StartsWith(".subckt Part a b params: q=1.602176634e-19\nR1 a b {q}", Assert.Single(model.Blocks).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_over_time_is_the_current_of_a_capacitor() =>
        Assert.Equal(["Bmelange_ddt_1 melange_ddt_1 0 V=V(a,b)", "Cmelange_ddt_1 melange_ddt_1 melange_ddt_1_i 1n", "Vmelange_ddt_1 melange_ddt_1_i 0 0", "B1 a b I=1p*(1e9*I(Vmelange_ddt_1))*tanh(V(a,b))"],
            Lines("B1 a b I=1p*ddt(V(a,b))*tanh(V(a,b))"));

    [Fact]
    public void Random_noise_is_left_out()
    {
        var model = LTspiceModelText.Write(".subckt Part a b\nB1 a b I=white(2e6*time)/100 rpar=1k\n.ends\n");
        Assert.True(model.LeavesOutNoise);
        Assert.Contains("B1 a b I=0/100", Assert.Single(model.Blocks).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_noise_formula_with_spaces_does_not_hide_what_follows()
    {
        var model = LTspiceModelText.Write(".subckt Part a b\nA1 0 a 0 0 0 0 b 0 OTA g=1m en=10n * (1 + freq/1k) linear vhigh=1e308 vlow=-1e308\n.ends\n");
        Assert.Null(model.Problem);
        Assert.True(model.LeavesOutNoise);
        Assert.Contains("I=(0.001*V(0,a))", Assert.Single(model.Blocks).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("I1 a b {1m*temper}", "Bmelange_I1 a b I=(1m*temper)")]
    [InlineData("V1 a b {1m*temper}", "V1 a melange_V1_warm 0")]
    [InlineData("B1 a b I=V(a)*2 NoJacob", "B1 a b I=V(a)*2")]
    public void Sources_are_written_in_words_that_ngspice_knows(string line, string written) =>
        Assert.Contains(written, Lines(line));

    [Fact]
    public void A_model_may_end_with_a_bracket_that_it_does_not_open() =>
        Assert.Contains(".model Q1 NPN(bf=100 cje=.5p)", Assert.Single(LTspiceModelText.Write(".model Q1 NPN bf=100 cje=.5p)\n").Blocks).Text, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void A_comment_with_a_hash_is_a_comment() => Assert.Null(LTspiceModelText.Write("*# made by someone\n.subckt Part a b\n*#\nR1 a b 1\n.ends\n").Problem);

    [Fact]
    public void Names_with_signs_are_spelled_out()
    {
        Assert.Equal(["R1 nmelange_a_2b_ b 1k", "B1 c d V=V(nmelange_a_2b_)"], Lines("R1 a+ b 1k", "B1 c d V=V(a+)"));
    }

    [Fact]
    public void Idealized_parts_become_sources()
    {
        Assert.StartsWith("Bmelange_D1 a b I=", Assert.Single(Lines("D1 a b DI", ".model DI D(Ron=1 Roff=1G Vfwd=.5 epsilon=.1 ilimit=1)")), StringComparison.Ordinal);
        Assert.StartsWith("Bmelange_S1 a b I=", Assert.Single(Lines("S1 a b c d SI", ".model SI SW(Ron=1 Roff=1G Vt=.5 Vh=-.1)")), StringComparison.Ordinal);
        Assert.StartsWith("Bmelange_A1 c 0 I=", Lines("A1 a b 0 0 0 0 c 0 OTA g=1m iout=1u vhigh=1e308 vlow=-1e308")[0], StringComparison.Ordinal);
        Assert.Equal(["S1 a b c d SI", ".model SI SW(ron=1 roff=1G vt=.5 vh=.1)"], Lines("S1 a b c d SI", ".model SI SW(Ron=1 Roff=1G Vt=.5 Vh=.1)"));
    }

    [Theory]
    [InlineData("AND", "((V(a)-0.5)>=0?1:0)*((V(b)-0.5)>=0?1:0)")]
    [InlineData("OR", "min(((V(a)-0.5)>=0?1:0)+((V(b)-0.5)>=0?1:0),1)")]
    [InlineData("XOR", "(abs(((V(a)-0.5)>=0?1:0)+((V(b)-0.5)>=0?1:0)-1)<0.5?1:0)")]
    [InlineData("AND ref=2", "((V(a)-2)>=0?1:0)*((V(b)-2)>=0?1:0)")]
    [InlineData("AND vhigh=5 vlow=1", "((V(a)-3)>=0?1:0)*((V(b)-3)>=0?1:0)")]
    public void Gates_look_at_the_pins_that_are_not_on_the_common(string gate, string value) =>
        Assert.Contains($"Bmelange_state_A1_in melange_state_A1_in 0 V={value}", Lines($"A1 a 0 b 0 0 0 c 0 {gate}"));

    [Theory]
    [InlineData("A1 a 0 0 0 0 0 b 0 SAMPLEHOLD", "LTspice's special function SAMPLEHOLD")]
    [InlineData("X1 a b {die}", "a subcircuit whose name is worked out")]
    [InlineData("A1 a 0 0 0 0 0 b 0 SCHMITT vh=-1", "a Schmitt trigger with a negative hysteresis")]
    [InlineData("A1 a 0 0 0 0 0 b 0 AND tau=1u trise=1u", "both tau and trise for the part A1")]
    [InlineData("L1 a b Flux=1m*x", "a nonlinear inductor (L1)")]
    [InlineData("B1 a b V=delay(V(c),1u)", "the function delay()")]
    [InlineData("C1 a b 1u foo=3", "'foo' for the part C1")]
    [InlineData(".step x 1 2 3", "LTspice's .step")]
    public void What_cannot_be_written_is_a_problem(string statement, string problem) => Assert.Equal(problem, Problem(statement));

    [Fact]
    public void Commands_are_never_written() => Assert.NotNull(LTspiceModelText.Write(".control\nshell rm x\n.endc\n").Problem);
}
