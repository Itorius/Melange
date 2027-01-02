using Melange.Analysis;
using Melange.Application;
using Melange.Application.Models;
using Melange.Core.Diagnostics;
using Melange.Library.Basic;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Results;
using Melange.Results.Digital;
using Melange.Results.Expressions;
using Melange.Results.Measurements;
using Melange.Results.Spectra;
using Melange.Simulation.CodeBlocks;
using Melange.Simulation.VerilogA;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>
/// The projects in <c>samples/</c>: they open, netlist without a complaint, are saved the way Melange saves them, and together
/// use every analysis, sweep, measurement and basic part. Where LTspice is installed, every profile runs.
/// </summary>
public sealed class SampleProjectTests(ITestOutputHelper output) : IDisposable
{
    /// <summary>Uses parts of the LTspice library, so it cannot be netlisted without LTspice.</summary>
    private const string NeedsLTspiceLibrary = "current-sink";

    private static readonly string Samples = Path.Combine(RepositoryRoot(), "samples");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-samples", Guid.NewGuid().ToString("N"));

    /// <summary>Written by hand before Melange could save.</summary>
    private const string HandWritten = "rc-lowpass";

    /// <summary>Use an analysis or function blocks that Melange runs on ngspice only.</summary>
    private static readonly string[] NeedsNgspice = ["rf-filter", "thermostat", NeedsConverters, NeedsOpenVaf, NeedsCompiler, NeedsVerilator];

    /// <summary>Has an ADC and a DAC, for ngspice 47 or later.</summary>
    private const string NeedsConverters = "adc-dac";

    /// <summary>Has a code block, and an ADC.</summary>
    private const string NeedsCompiler = "digital-buck";

    /// <summary>Has code blocks in Verilog.</summary>
    private const string NeedsVerilator = "sar-adc";

    /// <summary>Has a Verilog-A model.</summary>
    private const string NeedsOpenVaf = "tunnel-diode";

    public static TheoryData<string> Projects { get; } = [.. Names()];

    public static TheoryData<string> LTspiceProjects { get; } = [.. Names().Where(n => !NeedsNgspice.Contains(n))];

    /// <summary>The projects that run in both simulators.</summary>
    public static TheoryData<string> SharedProjects { get; } = [.. Names().Where(n => n != NeedsLTspiceLibrary && !NeedsNgspice.Contains(n))];

    public static TheoryData<string> SavedProjects { get; } = [.. Names().Where(n => n != HandWritten)];

    public static TheoryData<string> BasicProjects { get; } = [.. Names().Where(n => n != NeedsLTspiceLibrary)];

    /// <summary>The projects that run in an ngspice alone.</summary>
    public static TheoryData<string> NgspiceProjects { get; } = [.. Names().Where(n => n is not (NeedsLTspiceLibrary or NeedsOpenVaf or NeedsCompiler or NeedsVerilator))];

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(SavedProjects))]
    public void Files_are_written_as_Melange_saves_them(string name)
    {
        if (Environment.GetEnvironmentVariable("MELANGE_UPDATE_GOLDENS") == "1")
        {
            DocumentSession.Open(Path.Combine(Samples, name, name + ".mproj")).Session!.Save();
        }

        var session = Open(name);
        var copy = Path.Combine(_folder, name + ".mproj");
        session.Save(copy);

        // The header for code blocks is part of Melange, and is written beside them.
        foreach (var file in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != Library.CodeBlocks.CodeBlock.HeaderName))
        {
            var original = Path.Combine(Samples, name, Path.GetRelativePath(_folder, file));
            Assert.Equal(File.ReadAllText(original).ReplaceLineEndings("\n"), File.ReadAllText(file).ReplaceLineEndings("\n"));
        }
    }

    [Theory]
    [MemberData(nameof(BasicProjects))]
    public void Every_profile_netlists_without_a_diagnostic(string name)
    {
        var session = Open(name);
        Assert.NotNull(session.ActiveProfile);
        foreach (var profile in session.Profiles)
        {
            Assert.DoesNotContain(new NetlistService(LibraryCatalog.CreateBasic()).Netlist(session.Schematic, profile, NeedsNgspice.Contains(name) ? new NgspiceDialect() : new LTspiceDialect(), name).Diagnostics, d => d.Code != NetlistCodes.RenamedNode); // ngspice has no brackets in the names of nets
        }
    }

    [Theory]
    [MemberData(nameof(Projects))]
    public void Every_plot_layout_belongs_to_a_profile(string name)
    {
        var project = Open(name).Project;
        Assert.All(project.PlotLayouts, l => Assert.NotNull(project.FindProfile(l.Key)));
        Assert.All(project.PlotLayouts.Values, l => Assert.All(l.Expressions, e => Assert.Contains(e, l.Vectors)));
    }

    [Fact]
    public void Together_they_use_everything_a_profile_can_do()
    {
        var sessions = Names().Select(Open).ToList();
        var profiles = sessions.SelectMany(s => s.Profiles).ToList();
        var sweeps = profiles.SelectMany(p => p.Sweeps).ToList();
        var measurements = profiles.SelectMany(p => p.Measurements).ToList();
        var tolerances = profiles.Select(p => p.Tolerance).OfType<ToleranceSettings>().ToList();

        Covers([typeof(OperatingPoint), typeof(DcSweep), typeof(Ac), typeof(Noise), typeof(Tran), typeof(SParameters)], profiles.Select(p => p.Analysis.GetType()));
        Covers(Enum.GetValues<SweepTargetKind>(), sweeps.Select(s => s.Kind));
        Covers(Enum.GetValues<SweepSpacing>(), sweeps.Select(s => s.Spacing));
        Covers([typeof(RangeMeasurement), typeof(ValueAtMeasurement), typeof(ValueWhenMeasurement), typeof(IntervalMeasurement)], measurements.Select(m => m.GetType()));
        Covers(Enum.GetValues<RangeStatistic>(), measurements.OfType<RangeMeasurement>().Select(m => m.Statistic));
        Covers(Enum.GetValues<ToleranceMode>(), tolerances.Select(t => t.Mode));
        Covers(Enum.GetValues<ToleranceDistribution>(), tolerances.Where(t => t.Mode == ToleranceMode.MonteCarlo).Select(t => t.Distribution));
        Covers(BasicLibrary.All.Select(d => d.Name), sessions.SelectMany(s => s.Schematic.Sheets).SelectMany(s => s.Components).Where(c => c.Definition.Source == BasicLibrary.SourceId).Select(c => c.Definition.Name));

        Assert.Contains(profiles, p => p.Sweeps.Length > 1);
        Assert.Contains(profiles, p => p.CompressWaveforms);
        Assert.Contains(profiles, p => !p.Saves.IsEmpty);
        Assert.Contains(profiles, p => !p.Options.IsEmpty);
        Assert.Contains(profiles, p => p.Analysis is DcSweep { IsTemperature: true });
        Assert.Contains(profiles, p => p.Analysis is Tran { UseInitialConditions: true });

        Assert.Contains(sessions, s => !s.Project.Expressions.IsEmpty);
        Assert.Contains(sessions, s => s.Project.Expressions.Any(e => e.Formula.StartsWith("bin(logic(", StringComparison.Ordinal)));
        Assert.Contains(sessions, s => s.Project.Expressions.Any(e => e.Formula.Contains(":0]", StringComparison.Ordinal)));
        Assert.Contains(sessions.SelectMany(s => s.Schematic.Sheets), s => s.Taps.Any());
        Assert.Contains(sessions, s => !s.Schematic.Parts.IsEmpty);
        Assert.Contains(sessions.SelectMany(s => s.Schematic.Sheets), s => !s.Couplings.IsEmpty);
        Assert.Contains(sessions.SelectMany(s => s.Project.PlotLayouts.Values), l => l.Nyquist);
        Covers([GoalQuantity.UpperCutoff, GoalQuantity.PhaseMargin], profiles.SelectMany(p => p.Optimization?.Goals ?? []).Select(g => g.Quantity));
        foreach (var part in new[] { BasicLibrary.Resistor, BasicLibrary.Capacitor, BasicLibrary.Inductor })
        {
            var used = sessions.SelectMany(s => s.Schematic.Sheets).SelectMany(s => s.Components).Where(c => c.Definition.Name == part.Name).SelectMany(c => c.Properties.Keys);
            Covers(part.Parameters.Where(p => p.Group == "Parasitics").Select(p => p.Name), used);
        }

        void Covers<T>(IEnumerable<T> all, IEnumerable<T> used) => Assert.Empty(all.Except(used));
    }

    [Fact]
    public void The_LTspice_schematic_imports_with_its_block_and_analyses()
    {
        var (session, report) = Import();

        Assert.DoesNotContain(report, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Equal(["two-stage-filter", "rc-stage"], session.Schematic.Sheets.Select(s => s.Name));
        Assert.Equal([typeof(Tran), typeof(Ac)], session.Profiles.Select(p => p.Analysis.GetType()));
        Assert.All(session.Profiles, p => Assert.Single(p.Sweeps));
        Assert.Single(session.Profiles[0].Measurements);
    }

    [Theory]
    [Trait("Requires", "ltspice")]
    [MemberData(nameof(LTspiceProjects))]
    public async Task Every_profile_runs_in_LTspice(string name)
    {
        var session = Open(name);
        session.Save(Path.Combine(_folder, name + ".mproj"));
        await RunAllAsync(session, name);
    }

    [Fact]
    [Trait("Requires", "ltspice")]
    public async Task The_imported_schematic_runs_in_LTspice()
    {
        var (session, _) = Import();
        session.Save(Path.Combine(_folder, "imported.mproj"));
        await RunAllAsync(session, "imported");
    }

    /// <summary>Every profile of the projects of built-in parts.</summary>
    [Theory]
    [Trait("Requires", "ngspice")]
    [MemberData(nameof(NgspiceProjects))]
    public Task Every_profile_runs_in_ngspice(string name) => RunInNgspiceAsync(name, null);

    [Fact]
    [Trait("Requires", "openvaf")]
    public async Task The_Verilog_A_model_runs_in_ngspice_once_the_user_agrees()
    {
        var models = new VerilogAModels(new OpenVafCompiler(HostEnvironment.Current, Path.Combine(_folder, "compiled")), new ModelTrust(Path.Combine(_folder, "trusted.txt")));
        Assert.SkipWhen((await models.Compiler.DetectAsync(TestContext.Current.CancellationToken)).Count == 0, "OpenVAF is not installed.");
        await RunInNgspiceAsync(NeedsOpenVaf, models);
    }

    [Fact]
    [Trait("Requires", "ngspice")]
    public async Task The_code_block_regulates_the_buck_converter()
    {
        var code = new Application.Models.CodeBlocks(new CppCompiler(HostEnvironment.Current, null, Path.Combine(_folder, "compiled")), new ModelTrust(Path.Combine(_folder, "trusted.txt")));
        Assert.SkipWhen(await code.Compiler.DetectAsync(TestContext.Current.CancellationToken) is not { Problem: null }, "There is no C++ compiler.");
        await RunInNgspiceAsync(NeedsCompiler, null, code, (profile, data) =>
        {
            if (profile == "Load step")
            {
                double Of(string name) => data.Measurements.Single(m => m.Name == name).Value!.Value;
                Assert.Equal(5, Of("v_out"), 0.03);
                Assert.InRange(Of("ripple"), 0, 0.05);
                Assert.InRange(Of("dip"), 4.5, 4.97);
                Assert.InRange(Of("peak"), 5, 5.5);
            }
        });
    }

    [Fact]
    [Trait("Requires", "ngspice")]
    public async Task The_Verilog_blocks_find_the_number_of_a_voltage()
    {
        var code = new Application.Models.CodeBlocks(new CppCompiler(HostEnvironment.Current, null, Path.Combine(_folder, "compiled")), new ModelTrust(Path.Combine(_folder, "trusted.txt")));
        Assert.SkipWhen(await code.Compiler.DetectAsync(TestContext.Current.CancellationToken) is not { Problem: null }, "There is no C++ compiler.");
        Assert.SkipWhen(await code.Verilator.DetectAsync(TestContext.Current.CancellationToken) is not { Problem: null }, "There is no Verilator.");
        await RunInNgspiceAsync(NeedsVerilator, null, code, (profile, data) =>
        {
            // How many steps the number of each conversion is away from the voltage that was held.
            var errors = Enumerable.Range(0, data.Plots[0].Steps.Count).Select(s => ErrorsOf(data.Plots[0], s)).ToList();
            output.WriteLine($"  Largest error of each step: {string.Join(", ", errors.Select(e => $"{e.Max():0.0} of {e.Count} conversions"))}");
            Assert.Equal(profile switch { "Sine" => 44, "One conversion" => 2, _ => 11 }, errors[0].Count);
            Assert.InRange(errors[0].Max(), 0, 1.5);
            if (profile == "Slow DAC")
            {
                Assert.True(errors[2].Max() > 5, "The DAC has to be too slow for the clock.");
            }
        });

        static List<double> ErrorsOf(Plot plot, int step)
        {
            var (done, hold) = (Changes(plot, "D(done)", step), plot.Find("V(hold)")!);
            var bits = Enumerable.Range(0, 8).Select(b => Changes(plot, $"D(result_{b}_)", step)).ToList();
            var (start, count) = (plot.Steps[step].Start, plot.Steps[step].Count);
            return
            [
                .. done.Where((c, i) => i > 0 && c.Value > 0.5 && done[i - 1].Value < 0.5).Select(c =>
                {
                    var number = bits.Select((b, i) => b.Last(x => x.Time <= c.Time + 1e-9).Value > 0.5 ? 1 << i : 0).Sum();

                    // The last bit was compared one clock before, and the switch closes with this one.
                    var held = Enumerable.Range(start, count).MinBy(p => Math.Abs(plot.Scale![p] - (c.Time - 0.2e-6)));
                    return Math.Abs(hold[held] / (5 / 256.0) - number - 0.5);
                }),
            ];
        }

        static List<(double Time, double Value)> Changes(Plot plot, string name, int step)
        {
            var curve = DigitalCurve.Of(plot, plot.Find(name)!)!;
            var range = curve.Steps[step];
            return [.. Enumerable.Range(range.Start, range.Count).Select(p => (curve.Scale[p], curve.Values[p]))];
        }
    }

    private async Task RunInNgspiceAsync(string name, VerilogAModels? models, Application.Models.CodeBlocks? code = null, Action<string, Dataset>? check = null)
    {
        var session = Open(name);
        session.Save(Path.Combine(_folder, name + ".mproj"));
        var backend = new NgspiceBackend();
        var installation = (await backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "ngspice is not installed.");
        output.WriteLine($"ngspice {installation!.Version}: {installation.Executable}");
        if ((name is NeedsConverters or NeedsCompiler) && installation.IsBefore(47))
        {
            var refused = await new SimulationService(new NetlistService(LibraryCatalog.CreateBasic()), null, models, code)
                .RunAsync(session, session.Profiles[0].Name, backend, installation, new SimulationRunOptions(TimeSpan.FromMinutes(1)) { AgreeToCode = (_, _) => ValueTask.FromResult(true) }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Contains("needs ngspice 47 or later", refused.Outcome.Message, StringComparison.Ordinal);
            return;
        }

        await RunAllAsync(session, name, backend, installation, LibraryCatalog.CreateBasic(), session.Profiles, models, code, check);
    }

    private async Task RunAllAsync(DocumentSession session, string name)
    {
        var backend = new LTspiceBackend();
        var installation = (await backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        var library = LTspiceLibrarySource.For(installation, null, null);
        Assert.SkipWhen(library is null, "LTspice or its library is not installed.");
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(library!);
        await RunAllAsync(session, name, backend, installation!, catalog, session.Profiles);
    }

    private async Task RunAllAsync(DocumentSession session, string name, ISimulatorBackend backend, SimulatorInstallation installation, LibraryCatalog catalog, IEnumerable<SimulationProfile> profiles, VerilogAModels? models = null, Application.Models.CodeBlocks? code = null, Action<string, Dataset>? check = null)
    {
        var simulation = new SimulationService(new NetlistService(catalog), null, models, code);
        var options = new SimulationRunOptions(TimeSpan.FromMinutes(2)) { AgreeToModels = (_, _) => ValueTask.FromResult(true), AgreeToCode = (_, _) => ValueTask.FromResult(true) };

        foreach (var profile in profiles.ToList())
        {
            var result = await simulation.RunAsync(session, profile.Name, backend, installation, options, cancellationToken: TestContext.Current.CancellationToken);
            using var dataset = result.Dataset;
            output.WriteLine($"{name} / {profile.Name}: {result.Outcome.Status} in {result.Outcome.Duration.TotalSeconds:0.00} s, {dataset?.Plots[0].PointCount} points, {dataset?.Plots[0].Steps.Count} steps");
            foreach (var diagnostic in result.Diagnostics)
            {
                output.WriteLine($"  {diagnostic}");
            }

            Assert.True(result.Outcome.Succeeded, $"{name} / {profile.Name}: {result.Outcome.Message}\n{result.Netlist.Artifact.Text}");
            Assert.DoesNotContain(result.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
            var plot = dataset!.Plots[0];
            Describe(plot, dataset, profile);
            check?.Invoke(profile.Name, dataset);

            foreach (var measurement in profile.Measurements)
            {
                var values = dataset.Measurements.Where(m => string.Equals(m.Name, measurement.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                Assert.True(values.Count >= plot.Steps.Count, $"{name} / {profile.Name}: {measurement.Name} has {values.Count} values");
                Assert.All(values, v => Assert.False(v.Failed, $"{name} / {profile.Name}: {measurement.Name} failed in step {v.Step}"));
            }

            if (session.PlotLayoutOf(profile.Name) is { } layout)
            {
                foreach (var vector in layout.Vectors)
                {
                    // A named expression is plotted by its name.
                    var formula = session.Project.Expressions.Find(e => e.Name == vector)?.Formula ?? (layout.Expressions.Contains(vector) ? vector : null);
                    Assert.True(formula is null ? plot.Find(vector) is not null : TraceExpression.TryParse(formula, plot, out _, out _, In(plot)),
                        $"{name} / {profile.Name}: {vector} cannot be plotted. There are: {string.Join(", ", plot.Vectors.Select(v => v.Name))}");
                }
            }
        }
    }

    /// <summary>A vector of the results; ngspice has no brackets in names, so there D[3] of a bus is D_3_.</summary>
    private static Func<string, ResultVector?> In(Plot plot) => name => plot.Find(name) ?? plot.Find(name.Replace('[', '_').Replace(']', '_'));

    /// <summary>Writes what Melange reads off the results to the test's output, to look at after changing a sample.</summary>
    private void Describe(Plot plot, Dataset dataset, SimulationProfile profile)
    {
        foreach (var spread in dataset.Measurements.GroupBy(m => m.Name))
        {
            var values = spread.Where(v => v.Value is not null).Select(v => v.Value!.Value).ToList();
            output.WriteLine(values.Count > 12
                ? $"  {spread.Key}: {values[0]:G5}, from {values.Min():G5} to {values.Max():G5}"
                : $"  {spread.Key}: {string.Join(", ", spread.Select(v => $"{v.Value:G5}{(v.Phase is { } phase ? $" at {phase:0.0} deg" : "")}"))}");
        }

        if (plot.Kind == AnalysisKind.Noise)
        {
            var noise = NoiseSummary.Measure(plot)[0];
            output.WriteLine($"  noise: {noise.Output:G4} V out, {noise.Input:G4} in; {string.Join(", ", noise.Shares.Take(5).Select(s => $"{s.Vector.Name} {s.Share:P1}"))}");
        }

        var signal = plot.Find("V(loop)") ?? plot.Find("V(out)");
        if (plot.Kind == AnalysisKind.Ac && profile.Tolerance is null && signal is not null)
        {
            foreach (var response in FrequencyResponse.Measure(plot.Scale!, signal, plot.Steps))
            {
                output.WriteLine($"  -3 dB {response.UpperCutoff:G4} Hz, unity {response.UnityGain:G4} Hz, phase margin {response.PhaseMargin:0.0}, gain margin {response.GainMargin:0.0}");
            }
        }

        if (profile.Name.StartsWith("Distortion", StringComparison.Ordinal) && SpectrumPlot.Of(plot, new SpectrumSettings(SpectrumWindow.BlackmanHarris), out _) is { } spectrum)
        {
            output.WriteLine($"  THD {string.Join(", ", Distortion.Measure(spectrum, signal!).Select(d => $"{d?.Thd:P2} at {d?.Fundamental:G5} Hz"))}");
        }
    }

    private static DocumentSession Open(string name)
    {
        var (session, diagnostics) = DocumentSession.Open(Path.Combine(Samples, name, name + ".mproj"));
        Assert.Empty(diagnostics);
        return session!;
    }

    private static (DocumentSession Session, IReadOnlyList<Diagnostic> Report) Import()
    {
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new LTspicePrimitives());
        return ProjectImport.FromLTspice(Path.Combine(Samples, "ltspice-import", "two-stage-filter.asc"), catalog);
    }

    private static IEnumerable<string> Names() =>
        Directory.EnumerateFiles(Samples, "*.mproj", SearchOption.AllDirectories).Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal);

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Melange.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
