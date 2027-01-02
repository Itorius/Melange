using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Melange.Analysis;
using Melange.Application;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Results;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>
/// The same circuits on LTspice and ngspice. What LTspice gives is kept in <c>tests/fixtures/comparison</c>, so that
/// ngspice can be compared with it on a computer without LTspice. To write the files anew, run
/// <see cref="LTspice_gives_the_values_on_file"/> with <c>MELANGE_UPDATE_GOLDENS=1</c> where LTspice is installed.
/// </summary>
public sealed class SimulatorComparisonTests(ITestOutputHelper output) : IDisposable
{
    private const int Points = 16;
    private const string Made = "waveforms and options";

    /// <summary>How far the averages and RMS values may be apart, as a part of the largest value, and measurements.</summary>
    private const double Tolerance = 0.02, MeasurementTolerance = 0.1;

    /// <summary>LTspice's current into a gate without capacitance is what its solver leaves over, up to this part of the largest RMS current.</summary>
    private const double NoCurrent = 1e-4;

    private static readonly string Files = Path.Combine(Root(), "tests", "fixtures", "comparison");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IndentSize = 1,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-comparison", Guid.NewGuid().ToString("N"));

    private string? _version;
    private bool _isFmWrong;
    private IReadOnlyList<string> _imported = [];

    public static TheoryData<string> Circuits { get; } = [.. SampleProjectTests.SharedProjects.Select(p => p.Data), Made];

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>What one profile gave: its outcome, and samples of its signals.</summary>
    private sealed record ProfileValues(string Outcome, int Steps, IReadOnlyList<StepValues> Sampled, IReadOnlyDictionary<string, string> Measurements);

    /// <summary>Samples at the same places on the x axis in both simulators, and what sums up a signal between them.</summary>
    private sealed record StepValues(int Step, IReadOnlyDictionary<string, double> Parameters, string At, IReadOnlyDictionary<string, SignalValues> Signals);

    /// <param name="Values">Values separated by spaces; <c>re,im</c> for complex ones.</param>
    /// <param name="Range">The lowest and the highest value, the average and the RMS value, of a real signal over an axis.</param>
    private sealed record SignalValues(string Values, string? Range);

    [Theory]
    [Trait("Requires", "ltspice")]
    [MemberData(nameof(Circuits))]
    public async Task LTspice_gives_the_values_on_file(string name)
    {
        var backend = new LTspiceBackend();
        var found = await RunAsync(name, backend);
        var file = Path.Combine(Files, name + ".json");
        if (Environment.GetEnvironmentVariable("MELANGE_UPDATE_GOLDENS") == "1")
        {
            Directory.CreateDirectory(Files);
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(found, Json) + "\n", TestContext.Current.CancellationToken);
            return;
        }

        Compare(Read(name), found, name);
    }

    [Theory]
    [Trait("Requires", "ngspice")]
    [MemberData(nameof(Circuits))]
    public async Task Ngspice_agrees_with_LTspice(string name)
    {
        Assert.SkipUnless(File.Exists(Path.Combine(Files, name + ".json")), "There are no values of LTspice on file.");
        var found = await RunAsync(name, new NgspiceBackend());
        // ngspice 43 to 45 get this one signal wrong, and Melange has to say so.
        Assert.Equal(name == Made && _version?.Split('.')[0] is "43" or "44" or "45", _isFmWrong);
        Compare(Read(name), found, name);
    }

    private static Dictionary<string, ProfileValues> Read(string name) =>
        JsonSerializer.Deserialize<Dictionary<string, ProfileValues>>(File.ReadAllText(Path.Combine(Files, name + ".json")), Json)!;

    private async Task<Dictionary<string, ProfileValues>> RunAsync(string name, ISimulatorBackend backend)
    {
        var installation = (await backend.DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        Assert.SkipWhen(installation is null, $"{backend.DisplayName} is not installed.");
        output.WriteLine($"{backend.DisplayName} {installation!.Version}");
        _version = installation.Version;
        var session = name == Made ? MadeCircuit() : DocumentSession.Open(Path.Combine(Root(), "samples", name, name + ".mproj")).Session!;
        session.Save(Path.Combine(_folder, name + ".mproj"));
        _imported = [.. session.Schematic.Sheets.SelectMany(s => s.Components).Where(c => c.Definition.Source == ImportedModels.SourceId).Select(c => c.Designator.ToLowerInvariant())];
        var simulation = new SimulationService(new NetlistService(LibraryCatalog.CreateBasic()));
        var found = new Dictionary<string, ProfileValues>();
        foreach (var profile in session.Profiles.ToList())
        {
            var result = await simulation.RunAsync(session, profile.Name, backend, installation, new SimulationRunOptions(TimeSpan.FromMinutes(2)), cancellationToken: TestContext.Current.CancellationToken);
            using var data = result.Dataset;
            _isFmWrong |= result.Diagnostics.Any(d => d.Code == NgspiceCodes.VersionProblem);
            if (!result.Outcome.Succeeded)
            {
                output.WriteLine($"{profile.Name}: {result.Outcome.Message} {string.Join(' ', result.Diagnostics)}");
            }

            found[profile.Name] = ValuesOf(result.Outcome, data, profile);
        }

        return found;
    }

    private static ProfileValues ValuesOf(RunOutcome outcome, Dataset? data, SimulationProfile profile)
    {
        var measurements = (data?.Measurements ?? []).GroupBy(m => m.Name.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => string.Join(' ', g.OrderBy(m => m.Step).Select(m => m.Value is not { } v ? "failed" : m.Phase is { } p ? $"{Text(v)}@{Text(p)}" : Text(v))));
        if (data?.Plots.FirstOrDefault() is not { } plot)
        {
            return new ProfileValues(outcome.Status.ToString(), 0, [], measurements);
        }

        int[] which = [.. new[] { 0, plot.Steps.Count / 2, plot.Steps.Count - 1 }.Distinct()];
        return new ProfileValues(outcome.Status.ToString(), plot.Steps.Count, [.. which.Select(s => Sample(plot, plot.Steps[s], profile))], measurements);
    }

    /// <summary>The vectors, with the digital signals of ngspice as the voltages that LTspice has for them.</summary>
    private static IEnumerable<ResultVector> Voltages(Plot plot) => plot.Vectors.Concat(plot.Digital.Select(d => plot.Find($"V({d.Net})")!));

    private static StepValues Sample(Plot plot, StepRange step, SimulationProfile profile)
    {
        var x = plot.Scale?.ToArray(step.Start, step.Count) ?? [];
        double[] at = x.Length < 2 ? [] : [.. Enumerable.Range(0, Points).Select(i => Place(i / (Points - 1.0)))];
        return new StepValues(step.Index, step.Parameters.ToDictionary(p => p.Key.ToLowerInvariant(), p => p.Value), string.Join(' ', at.Select(Text)), Voltages(plot).DistinctBy(v => v.Name.ToLowerInvariant()).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(v => NameOf(v), Signal));

        // ngspice has no brackets in names: there, D[3] of a bus is D_3_.
        static string NameOf(ResultVector vector) => vector.Name.ToLowerInvariant().Replace('[', '_').Replace(']', '_');

        double Place(double part)
        {
            var (from, to) = profile.Analysis is Tran tran ? (x[0], x[0] + (tran.Stop.Value - (tran.Start?.Value ?? 0))) : (x[0], x[^1]);
            return profile.Analysis is Ac or Noise && from > 0 ? from * Math.Pow(to / from, part) : from + ((to - from) * part);
        }

        SignalValues Signal(ResultVector vector)
        {
            var y = new Complex[step.Count];
            vector.ReadComplex(step.Start, y);
            if (at.Length == 0)
            {
                return new SignalValues(y.Length == 0 ? "" : Value(y[0]), null);
            }

            string? range = null;
            if (!vector.IsComplex)
            {
                double sum = 0, squares = 0;
                for (var i = 1; i < x.Length; i++)
                {
                    var (a, b, dx) = (y[i - 1].Real, y[i].Real, Math.Abs(x[i] - x[i - 1]));
                    sum += (a + b) / 2 * dx;
                    squares += ((a * a) + (a * b) + (b * b)) / 3 * dx;
                }

                var width = Math.Abs(x[^1] - x[0]);
                range = string.Join(' ', new[] { y.Min(v => v.Real), y.Max(v => v.Real), sum / width, Math.Sqrt(squares / width) }.Select(Text));
            }

            return new SignalValues(string.Join(' ', at.Select(p => Value(Between(x, y, p)))), range);

            string Value(Complex value) => vector.IsComplex ? $"{Text(value.Real)},{Text(value.Imaginary)}" : Text(value.Real);
        }
    }

    private static Complex Between(double[] x, Complex[] y, double at)
    {
        var up = x[^1] >= x[0];
        int low = 0, high = x.Length - 1;
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            (low, high) = x[middle] <= at == up ? (middle, high) : (low, middle);
        }

        return x[high] == x[low] ? y[high] : y[low] + ((y[high] - y[low]) * Math.Clamp((at - x[low]) / (x[high] - x[low]), 0, 1));
    }

    private void Compare(Dictionary<string, ProfileValues> expected, Dictionary<string, ProfileValues> found, string name)
    {
        var problems = new List<string>();
        void Fail(string profile, string problem)
        {
            output.WriteLine($"  DIFFERENT: {problem}");
            problems.Add($"{profile}: {problem}");
        }

        foreach (var (profile, reference) in expected)
        {
            var actual = found[profile];
            output.WriteLine($"{name} / {profile}: {reference.Outcome}, {actual.Outcome}, {reference.Steps} and {actual.Steps} steps");
            if (reference.Outcome != actual.Outcome || reference.Steps != actual.Steps)
            {
                problems.Add($"{profile}: {reference.Outcome} with {reference.Steps} steps, but {actual.Outcome} with {actual.Steps}");
                continue;
            }

            foreach (var (step, other) in reference.Sampled.Zip(actual.Sampled))
            {
                if (!AreSame(step.Parameters, other.Parameters))
                {
                    Fail(profile, $"step {step.Step} is {string.Join(' ', step.Parameters)}, but {string.Join(' ', other.Parameters)}");
                }

                if (Ends(step.At) is var (from, to) && Ends(other.At) is var (otherFrom, otherTo) && Math.Max(Math.Abs(from - otherFrom), Math.Abs(to - otherTo)) > 0.001 * Math.Abs(to - from))
                {
                    Fail(profile, $"step {step.Step} goes from {from} to {to}, but {otherFrom} to {otherTo}");
                }

                foreach (var missing in step.Signals.Keys.Except(other.Signals.Keys).Where(s => !IsKnownToBeMissing(s)))
                {
                    Fail(profile, $"there is no {missing}");
                }

                foreach (var extra in other.Signals.Keys.Except(step.Signals.Keys).Where(s => !IsInsideImported(s) && !IsLogicInput(s, other.Signals[s])))
                {
                    Fail(profile, $"LTspice has no {extra}");
                }

                var largest = step.Signals.Where(s => s.Key[0] == 'i' && s.Value.Range is not null).Select(s => Size(Whole(s.Value.Range!))).DefaultIfEmpty(0).Max();
                foreach (var (signal, values) in step.Signals.Where(s => other.Signals.ContainsKey(s.Key) && !(_isFmWrong && s.Key == "v(sffm)")))
                {
                    var (points, ranges) = (Off(values.Values, other.Signals[signal].Values), values.Range is null ? 0 : Off(values.Range, other.Signals[signal].Range ?? ""));
                    // Over time, a small difference in when something switches makes a large one at a point, so what counts is the whole.
                    var different = values.Range is null ? IsRounding(name, profile, signal) ? 0 : points
                        : IsBodyCurrent(signal) ? Off(Average(values.Range), Average(other.Signals[signal].Range ?? ""), Size(values.Range))
                        : signal[0] == 'i' && Math.Max(Size(Whole(values.Range)), Size(Whole(other.Signals[signal].Range ?? ""))) < NoCurrent * largest ? 0 : Off(Whole(values.Range), Whole(other.Signals[signal].Range ?? ""), Size(values.Range));
                    if (different > Tolerance && !(name == Made && profile == "Operating point" && signal is "v(slow)" or "i(rs)" or "i(vpulse)"))
                    {
                        Fail(profile, $"step {step.Step} {signal} by {different:P1}");
                    }

                    if (points > 0.001 || ranges > 0.001)
                    {
                        output.WriteLine($"  step {step.Step} {signal}: points {points:P2}, range {ranges:P2}   [{values.Range}] [{other.Signals[signal].Range}]");
                    }
                }
            }

            foreach (var (measurement, values) in reference.Measurements)
            {
                if (actual.Measurements.GetValueOrDefault(measurement) is not { } measured || Off(values.Replace('@', ','), measured.Replace('@', ',')) > MeasurementTolerance)
                {
                    Fail(profile, $"{measurement} is {Short(values)}, but {Short(actual.Measurements.GetValueOrDefault(measurement) ?? "missing")}");
                }

                output.WriteLine($"  {measurement}: {Short(values)} | {Short(actual.Measurements.GetValueOrDefault(measurement) ?? "missing")}");
            }
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));

        static (double From, double To) Ends(string at) =>
            at.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } x ? (double.Parse(x[0], CultureInfo.InvariantCulture), double.Parse(x[^1], CultureInfo.InvariantCulture)) : default;

        static string Short(string values) => values.Length > 160 ? values[..160] + "..." : values;
    }

    /// <summary>
    /// ngspice does not give the flux of an inductor, nor the current of a transistor's substrate, which LTspice has also for
    /// transistors without one.
    /// </summary>
    private static bool IsKnownToBeMissing(string signal) => signal.EndsWith(":flux", StringComparison.Ordinal) || (signal.StartsWith("is(", StringComparison.Ordinal) && signal[(signal.LastIndexOfAny([':', '(']) + 1)..].StartsWith('q'));

    /// <summary>LTspice does not save what is inside a part of a model file; ngspice does.</summary>
    private bool IsInsideImported(string signal) => _imported.Any(i => signal.Contains($"({i}:", StringComparison.Ordinal) && !signal.StartsWith("ix(", StringComparison.Ordinal));

    /// <summary>A port of a block with only logic inputs on it. They take no current, and LTspice leaves it out.</summary>
    private static bool IsLogicInput(string signal, SignalValues values) => signal.StartsWith("ix(", StringComparison.Ordinal) && values.Range is not null && Size(values.Range) < 1e-9;

    /// <summary>
    /// The current into the body of a MOSFET. When it switches, that is short spikes through its capacitance, whose height and
    /// RMS value depend on the time steps; their charge, and so the average, does not.
    /// </summary>
    private static bool IsBodyCurrent(string signal) => signal.StartsWith("ib(", StringComparison.Ordinal) && signal[(signal.LastIndexOfAny([':', '(']) + 1)..].StartsWith('m');

    /// <summary>
    /// The coupling capacitor of the op-amp example is 1 F and has no current above 5 MHz. There it turns the last digit of its
    /// voltage into up to a microampere. The profiles that start at 10 Hz check its current.
    /// </summary>
    private static bool IsRounding(string name, string profile, string signal) => name == "opamp-stability" && profile == "Nyquist plot" && signal is "i(c1)" or "i(v1)";

    /// <summary>Whether two steps are at the same values: LTspice writes a source of 100u as 9.999999999999999e-05.</summary>
    private static bool AreSame(IReadOnlyDictionary<string, double> a, IReadOnlyDictionary<string, double> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var value) && Math.Abs(p.Value - value) <= 1e-9 * Math.Abs(p.Value));

    private static string Average(string range) => string.Join(' ', range.Split(' ').Skip(2).Take(1));

    /// <summary>The average and the RMS value.</summary>
    private static string Whole(string range) => string.Join(' ', range.Split(' ').Skip(2));

    private static double Size(string values) => Numbers(values).Max(v => v.Magnitude);

    /// <summary>The largest difference, as a part of the largest value.</summary>
    private static double Off(string expected, string found, double? of = null)
    {
        var (a, b) = (Numbers(expected), Numbers(found));
        var size = of ?? a.Concat(b).Max(v => v.Magnitude);
        return a.Count != b.Count ? double.PositiveInfinity : size < 1e-11 ? 0 : a.Zip(b, (x, y) => (x - y).Magnitude).Max() / size;
    }

    private static List<Complex> Numbers(string text) => [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
    {
        var parts = w.Split(',').Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToList();
        return new Complex(parts[0], parts.ElementAtOrDefault(1));
    })];

    private static string Text(double value) => value.ToString("G6", CultureInfo.InvariantCulture);

    /// <summary>Every waveform a source can have, and what the examples do not use.</summary>
    private static DocumentSession MadeCircuit()
    {
        var objects = new List<SheetObject>();
        var x = 0;
        Source("pulse", "PULSE(0 1 10u 5u 10u 100u 300u)");
        Source("pulses", "PULSE(-1 2 0 1u 1u 50u 200u 3)");
        Source("sine", "SINE(1 2 5k 100u 1k 45)");
        Source("exp", "EXP(0 1 100u 50u 500u 100u)");
        Source("sffm", "SFFM(0 1 10k 3 1k)");
        Source("pwl", "PWL(0 0 100u 1 200u 1 +50u -1)");
        Part("resistor", "Rk", "sine", "coupled", ("value", "{2*k}"));
        Part("inductor", "La", "coupled", "0", ("value", "1m"), ("rser", "1"));
        Part("inductor", "Lb", "second", "0", ("value", "4m"));
        Part("resistor", "Rl", "second", "0", ("value", "1k"));
        Part("resistor", "Rd", "sine", "rectified", ("value", "100"));
        Part("diode", "Dd", "rectified", "0");
        objects.Add(new Directive(ObjectId.NewId(), new(0, 500), ".param k=50\nK1 La Lb 0.9\n.ic V(slow)=0.5"));
        Part("resistor", "Rs", "pulse", "slow", ("value", "1k"));
        Part("capacitor", "Cs", "slow", "0", ("value", "1u"));
        var tran = new Tran(new Time(1e-3), MaxStep: new Time(1e-6));
        SimulationProfile[] profiles =
        [
            new("Transient", tran),
            new("Late start", tran with { Start = new Time(2e-4) }),
            new("Initial conditions", tran with { UseInitialConditions = true }),
            new SimulationProfile("Hot", tran).WithOption("temp", "100"),
            new("Operating point", new OperatingPoint()),
            new("Temperature", new DcSweep(DcSweep.Temperature, 0, 100, 10)),
        ];
        return DocumentSession.New(new Project("made") { Schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(objects)), Profiles = [.. profiles] });

        void Source(string net, string value) => Part("voltage", "V" + net, net, "0", ("value", value));

        void Part(string kind, string name, string from, string to, params (string, string)[] properties)
        {
            objects.Add(new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:" + kind), name, new(x += 200, 0)) { Properties = PropertyBag.Create(properties) });
            Net(from, 0);
            Net(to, 64);
        }

        void Net(string net, int y) => objects.Add(net == "0"
            ? new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:ground"), $"G{objects.Count}", new(x, y))
            : new NetLabel(ObjectId.NewId(), new(x, y), net));
    }

    private static string Root()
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
