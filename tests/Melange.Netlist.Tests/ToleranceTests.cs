using Melange.Analysis;
using Melange.Core.Units;
using Melange.Library;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

/// <summary>Monte Carlo and worst case: which parts vary, the values of each run, and the netlist that uses them.</summary>
public class ToleranceTests
{
    private static ElaborationResult Elaborate(ToleranceSettings settings, params Circuit[] circuits) =>
        new Elaborator(ComponentCatalog.Basic).Elaborate(Circuit.Document(circuits), new SimulationProfile("Spread", new OperatingPoint()) { Tolerance = settings }, "Spread");

    private static ToleranceRuns Runs(ToleranceSettings settings, params Circuit[] circuits)
    {
        var result = Elaborate(settings, circuits);
        Assert.Empty(result.Diagnostics);
        return result.Document.Tolerance!;
    }

    /// <summary>V1 (a to 0) and the given parts in parallel with it.</summary>
    private static Circuit Parallel(params (string Kind, string Designator, (string, string)[] Properties)[] parts)
    {
        var c = new Circuit();
        c.Part("voltage", "V1", 0, 0, ("value", "1"));
        c.Part("ground", "G1", 0, 64);
        c.Label("a", 0, 0);
        var x = 0;
        foreach (var (kind, designator, properties) in parts)
        {
            x += 100;
            c.Part(kind, designator, x, 0, properties);
            c.Label("a", x, 0);
            c.Part("ground", "G" + designator, x, 64);
        }

        return c;
    }

    private static Circuit Resistors(int count) =>
        Parallel([.. Enumerable.Range(1, count).Select(i => ("resistor", $"R{i}", new[] { ("value", "1k") }))]);

    [Fact]
    public void Parts_use_their_own_tolerance_or_the_one_of_their_kind()
    {
        var runs = Runs(new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = 20, Inductors = null }, Parallel(
            ("resistor", "R1", [("value", "4k7")]),
            ("resistor", "R2", [("value", "1k"), ("tol", "5%")]),
            ("resistor", "R3", [("value", "1k"), ("tol", "0")]),
            ("capacitor", "C1", [("value", "{2*c}")]),
            ("inductor", "L1", [("value", "1m")]),
            ("inductor", "L2", [("value", "1m"), ("tol", "2.5")])));

        Assert.Equal(21, runs.Count);
        Assert.Equal([("C1", 0.1, null), ("L2", 0.025, 1e-3), ("R1", 0.01, 4700.0), ("R2", 0.05, 1000.0)], runs.Parts.Select(p => (p.DisplayName, p.Tolerance, p.Nominal)));
        Assert.All(runs.Parts, p =>
        {
            Assert.Equal(21, p.Deviations.Length);
            Assert.Equal(0, p.Deviations[0]);
            Assert.All(p.Deviations, d => Assert.InRange(d, -p.Tolerance, p.Tolerance));
            Assert.Equal(20, p.Deviations.Skip(1).Distinct().Count());
        });
    }

    [Fact]
    public void An_equation_has_no_tolerance()
    {
        var resistor = new LTspicePrimitives().LoadDefinition("res")!;
        var diagnostics = new Melange.Core.Diagnostics.DiagnosticCollector();
        double? Of(string value) => PartTolerance.Of(resistor, new Dictionary<string, string> { ["value"] = value }, default, "R1", new ToleranceSettings(ToleranceMode.MonteCarlo) { Resistors = 5 }, diagnostics);

        Assert.Equal(0.05, Of("1k"));
        Assert.Null(Of("R=V(a)*2"));
    }

    [Fact]
    public void Random_values_are_repeatable_and_do_not_depend_on_other_parts_or_the_number_of_runs()
    {
        var settings = new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = 10 };
        var first = Runs(settings, Resistors(2)).Parts[0].Deviations;

        // Written down, so that a new version cannot change them unnoticed.
        Assert.Equal(first, Runs(settings, Resistors(2)).Parts[0].Deviations);
        Assert.Equal(first, Runs(settings with { Runs = 30 }, Resistors(5)).Parts[0].Deviations.Take(11));
        Assert.NotEqual(first, Runs(settings with { Seed = 2 }, Resistors(2)).Parts[0].Deviations);
        Assert.NotEqual(first, Runs(settings, Resistors(2)).Parts[1].Deviations);
        Assert.Equal([0, 0.0091927, 0.0041191], first.Take(3));
    }

    [Theory]
    [InlineData(ToleranceDistribution.Uniform, 0.57735)] // 1/sqrt(3)
    [InlineData(ToleranceDistribution.Normal, 0.3289)] // 1/3, a little less because nothing lies beyond the limits
    public void Values_are_spread_as_asked(ToleranceDistribution distribution, double sigma)
    {
        var runs = Runs(new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = 1000, Distribution = distribution }, Resistors(20));
        var values = runs.Parts.SelectMany(p => p.Deviations.Skip(1)).Select(d => d / 0.01).ToList();

        Assert.Equal(0, values.Average(), 0.02);
        Assert.Equal(sigma, Math.Sqrt(values.Average(v => v * v)), 0.01);
        Assert.InRange(values.Max(), 0.95, 1);
        Assert.InRange(values.Min(), -1, -0.95);

        // Parts do not move together.
        var (a, b) = (runs.Parts[0].Deviations, runs.Parts[1].Deviations);
        Assert.Equal(0, a.Zip(b, (x, y) => x * y / 1e-4).Average() / (sigma * sigma), 0.12);
    }

    [Fact]
    public void Worst_case_has_every_combination_of_limits_once()
    {
        var runs = Runs(new ToleranceSettings(ToleranceMode.WorstCase), Resistors(3));

        Assert.Equal(9, runs.Count);
        var combinations = Enumerable.Range(1, 8).Select(run => string.Concat(runs.Parts.Select(p => p.Deviations[run] > 0 ? '+' : '-'))).ToList();
        Assert.Equal(8, combinations.Distinct().Count());
        Assert.All(runs.Parts, p => Assert.All(p.Deviations.Skip(1), d => Assert.Equal(0.01, Math.Abs(d))));
    }

    [Fact]
    public void What_cannot_run_is_an_error()
    {
        var worst = new ToleranceSettings(ToleranceMode.WorstCase);
        Assert.Contains("11 have a tolerance", Error(Elaborate(worst, Resistors(11))), StringComparison.Ordinal);
        Assert.Equal(1025, Runs(worst, Resistors(10)).Count);
        Assert.Contains("No part has a tolerance", Error(Elaborate(worst with { Resistors = null }, Resistors(2))), StringComparison.Ordinal);
        Assert.Contains("'much' is not a tolerance", Error(Elaborate(worst, Parallel(("resistor", "R1", [("value", "1k"), ("tol", "much")]), ("resistor", "R2", [("value", "1k")])))), StringComparison.Ordinal);

        var stepped = Resistors(1);
        stepped.Directive(".step param x 1 2 1");
        Assert.Contains(".step", Error(Elaborate(worst, stepped)), StringComparison.Ordinal);

        static string Error(ElaborationResult result)
        {
            Assert.True(result.HasErrors);
            return Assert.Single(result.Diagnostics).Message;
        }
    }

    [Fact]
    public void A_tolerance_is_ignored_without_tolerance_runs()
    {
        var result = new Elaborator(ComponentCatalog.Basic).Elaborate(Parallel(("resistor", "R1", [("value", "1k"), ("tol", "5")])).Document(), new SimulationProfile("Bias", new OperatingPoint()), "Plain");
        var artifact = new LTspiceDialect().Write(result.Document);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(artifact.Diagnostics);
        Assert.Null(artifact.Tolerance);
        Assert.Contains("R1 a 0 1k\n", artifact.Text, StringComparison.Ordinal);
    }

    /// <summary>A block with R1 in it, used twice inside another block, which is used twice.</summary>
    [Fact]
    public void Every_use_of_a_block_varies_on_its_own()
    {
        var inner = new Circuit("Inner");
        inner.Part("resistor", "R1", 0, 0, ("value", "{R}"));
        inner.Port("p", 0, 0);
        inner.Part("ground", "G1", 0, 64);
        inner.Directive(".param R=1k");
        var outer = new Circuit("Outer");
        outer.Block(inner.Sheet, "X1", 0, 0, ("R", "2k"));
        outer.Block(inner.Sheet, "X2", 0, 200);
        outer.Port("p", 0, 0);
        outer.Label("p", 0, 200);
        outer.Label("p", 0, 0);
        var top = Parallel(("resistor", "R1", [("value", "1M")]));
        top.Block(outer.Sheet, "X1", 600, 0);
        top.Block(outer.Sheet, "X2", 600, 200);
        top.Label("a", 600, 0);
        top.Label("a", 600, 200);

        var result = Elaborate(new ToleranceSettings(ToleranceMode.MonteCarlo) { Runs = 12 }, top, outer, inner);
        Assert.False(result.HasErrors, string.Join('\n', result.Diagnostics));
        var artifact = new LTspiceDialect().Write(result.Document);

        Assert.Equal(["R1", "X1:X1:R1", "X1:X2:R1", "X2:X1:R1", "X2:X2:R1"], artifact.Tolerance!.Parts.Select(p => p.Element));
        Assert.Equal(5, artifact.Tolerance.Parts.Select(p => p.Deviations[1]).Distinct().Count());
        Golden.Verify("tolerance-nested", "ltspice.net", artifact.Text);

        // The same values: the parameters are the same, and so are their numbers.
        var ngspice = new NgspiceDialect().Write(result.Document);
        Assert.Empty(ngspice.Diagnostics);
        Assert.Same(artifact.Tolerance, ngspice.Tolerance);
        Golden.Verify("tolerance-nested", "ngspice.cir", ngspice.Text);
    }

    [Fact]
    public void Settings_are_checked()
    {
        static IEnumerable<string> Problems(ToleranceSettings settings, params ParameterSweep[] sweeps) =>
            new SimulationProfile("P", new Tran(new Time(1))) { Tolerance = settings, Sweeps = [.. sweeps] }.Validate().Select(d => d.Code);

        var valid = new ToleranceSettings(ToleranceMode.MonteCarlo);
        Assert.Empty(Problems(valid));
        Assert.Equal([AnalysisCodes.Tolerance], Problems(valid with { Runs = 0 }));
        Assert.Equal([AnalysisCodes.Tolerance], Problems(valid with { Runs = 1001 }));
        Assert.Empty(Problems(valid with { Mode = ToleranceMode.WorstCase, Runs = 0 }));
        Assert.Equal([AnalysisCodes.Tolerance], Problems(valid with { Capacitors = 100 }));
        Assert.Equal([AnalysisCodes.Tolerance], Problems(valid, ParameterSweep.Linear(SweepTargetKind.Parameter, "R", 1, 2, 1)));
    }
}
