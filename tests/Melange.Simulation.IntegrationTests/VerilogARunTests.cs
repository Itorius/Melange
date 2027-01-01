using Melange.Analysis;
using Melange.Application;
using Melange.Application.Models;
using Melange.Core;
using Melange.IO;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Results;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulation.VerilogA;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Compiles Verilog-A models with the installed OpenVAF and runs them in the installed ngspice. Skipped where one of them is not installed.</summary>
[Trait("Requires", "openvaf")]
public sealed class VerilogARunTests : IDisposable
{
    private const string Resistor = """
        `include "disciplines.vams"

        module warm_resistor(p, n);
            inout p, n;
            electrical p, n;
            (* desc="Resistance", units="Ohm", type="instance" *) parameter real r = 1k from (0:inf);
            parameter real scale = 1;
            parameter string kind = "ohmic";

            analog begin
                if (kind == "ohmic")
                    I(p, n) <+ scale * V(p, n) / r;
                I(p, n) <+ white_noise(4 * `P_K * $temperature * scale / r, "thermal");
            end
        endmodule
        """;

    // Called like a device of ngspice's own, which has to work all the same.
    private const string Diode = """
        `include "constants.vams"
        `include "disciplines.vams"
        `include "sub folder/law.va"

        module diode(a, k);
            inout a, k;
            electrical a, k;
            parameter real is = 1e-14 from (0:inf);
            parameter real n = 1 from (0:inf);

            analog I(a, k) <+ `LAW(is, V(a, k), n * $vt);
        endmodule
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange integration é", Guid.NewGuid().ToString("N"));
    private readonly NgspiceBackend _backend = new();
    private readonly List<SheetObject> _objects = [];
    private readonly List<Sheet> _blocks = [];
    private int _x;
    private VerilogAModels _models = null!;

    public VerilogARunTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "models", "sub folder"));
        Write("resistor.va", Resistor.Replace("`include \"disciplines.vams\"", "`include \"constants.vams\"\n`include \"disciplines.vams\"", StringComparison.Ordinal));
        Write("diode.va", Diode);
        Write("sub folder/law.va", "`define LAW(i0, v, vt) ((i0) * \\\n  (limexp((v) / (vt)) - 1))\n");
    }

    public void Dispose()
    {
        for (var tries = 1; Directory.Exists(_folder); tries++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
            }
            catch (Exception e) when (tries < 40 && e is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50);
            }
        }
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder, "models", name);
        File.WriteAllText(path, text);
        return path;
    }

    private static ComponentInstance NewPart(string kind, string name, int x, int y, params (string, string)[] properties) =>
        new(ObjectId.NewId(), ComponentRef.Parse(kind), name, new(x, y)) { Properties = PropertyBag.Create(properties) };

    private LibraryCatalog Catalog()
    {
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new ImportedModels([Path.Combine(_folder, "models")]));
        return catalog;
    }

    /// <summary>A part with its pins on nets; "0" is ground.</summary>
    private ComponentInstance Part(List<SheetObject> sheet, string kind, string name, string[] nets, params (string, string)[] properties)
    {
        var part = NewPart(kind.Contains(':', StringComparison.Ordinal) ? kind : "melange-basic:" + kind, name, _x += 400, 0, properties);
        sheet.Add(part);
        foreach (var (pin, net) in new BlockCatalog(Catalog(), _blocks.Aggregate(SchematicDocument.Empty, (d, b) => d.AddSheet(b))).Find(part.Definition.ToString())!.Pins.Zip(nets))
        {
            var (x, y) = (_x + pin.Position.X, pin.Position.Y);
            sheet.Add(net == "0" ? NewPart("melange-basic:ground", $"G{_x}{pin.Name}", x, y) : new NetLabel(ObjectId.NewId(), new(x, y), net));
        }

        return part;
    }

    private async Task<RunResult> RunAsync(SimulationAnalysis analysis, Func<Project, Project>? change = null, SimulationRunOptions? options = null)
    {
        var token = TestContext.Current.CancellationToken;
        var installation = (await _backend.DetectAsync(token)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "ngspice is not installed.");
        _models ??= new VerilogAModels(new OpenVafCompiler(HostEnvironment.Current, Path.Combine(_folder, "compiled")), new ModelTrust(Path.Combine(_folder, "trusted.txt")));
        Assert.SkipWhen((await _models.Compiler.DetectAsync(token)).Count == 0, "OpenVAF is not installed.");
        Assert.SkipWhen(int.Parse(installation.Version!.Split('.')[0], System.Globalization.CultureInfo.InvariantCulture) < 44, "This ngspice is too old for the models of the present OpenVAF.");

        var top = new Sheet(ObjectId.NewId(), "Main").With(_objects);
        var project = new Project("test") { Schematic = _blocks.Aggregate(SchematicDocument.Empty.AddSheet(top), (d, b) => d.AddSheet(b)), Profiles = [new SimulationProfile("p", analysis)] };
        var session = DocumentSession.New(change?.Invoke(project) ?? project);
        session.Save(Path.Combine(_folder, "project", "test.mproj"));
        return await new SimulationService(new NetlistService(Catalog()), null, _models)
            .RunAsync(session, "p", _backend, installation, options ?? new SimulationRunOptions(TimeSpan.FromMinutes(1)), cancellationToken: token);
    }

    private static Dataset Results(RunResult result)
    {
        Assert.True(result.Outcome.Succeeded, $"{result.Outcome.Message}\n{string.Join('\n', result.Diagnostics)}\n{result.Netlist.Artifact.Text}");
        Assert.Empty(result.Diagnostics);
        return result.Dataset!;
    }

    [Fact]
    public async Task Parts_have_their_own_values_for_a_model_s_parameters()
    {
        Part(_objects, "voltage", "V1", ["in", "0"], ("value", "1"));
        Part(_objects, "models:resistor.va/warm_resistor", "N1", ["in", "0"]);
        Part(_objects, "models:resistor.va/warm_resistor", "N2", ["in", "0"], ("r", "2k"), ("scale", "3"), ("m", "2"));
        Part(_objects, "models:resistor.va/warm_resistor", "N3", ["in", "0"], ("kind", "none"));

        var result = await RunAsync(new OperatingPoint());
        using var data = Results(result);

        Assert.Equal(1e-3, data.Plots[0].Find("Ix(N1:p)")![0], 1e-9);
        Assert.Equal(3e-3, data.Plots[0].Find("Ix(N2:p)")![0], 1e-9);
        Assert.Equal(-3e-3, data.Plots[0].Find("Ix(N2:n)")![0], 1e-9);
        Assert.Equal(0, data.Plots[0].Find("Ix(N3:p)")![0], 1e-9);
        Assert.Empty(Directory.EnumerateFiles(result.Folder!.Path, "*.osdi"));
    }

    [Fact]
    public async Task A_part_made_in_the_part_editor_is_simulated()
    {
        var reference = new ComponentRef(PartDraft.SourceId, "Warm");
        var made = PartDraft.VerilogA(Resistor.Replace("`include \"disciplines.vams\"", "`include \"constants.vams\"\n`include \"disciplines.vams\"", StringComparison.Ordinal)).Build(reference).Part!;
        var part = NewPart(reference.ToString(), "N1", 5000, 0, ("r", "2k"));
        _objects.Add(part);
        _objects.Add(new NetLabel(ObjectId.NewId(), part.Position + made.Definition.Pins[0].Position, "in"));
        _objects.Add(NewPart("melange-basic:ground", "G9", 5000 + made.Definition.Pins[1].Position.X, made.Definition.Pins[1].Position.Y));
        Part(_objects, "voltage", "V1", ["in", "0"], ("value", "1"));

        Project Keep(Project p) => p with { Schematic = new SavePart(new ProjectPart(reference, PartFile.Write(made.Reference, made.Definition, made.Symbol))).Apply(p.Schematic) };

        // To another user the part is one that came with the project. The editor has the one who wrote it agree by saving it.
        Assert.Contains((await RunAsync(new OperatingPoint(), Keep)).Diagnostics, d => d.Code == "verilog-a.not-allowed");
        _models.Trust.Add([made.Definition.VerilogA!.Hash]);
        using var data = Results(await RunAsync(new OperatingPoint(), Keep));

        Assert.Equal(0.5e-3, data.Plots[0].Find("Ix(N1:p)")![0], 1e-9);
    }

    [Fact]
    public async Task A_module_called_like_a_device_of_ngspice_works_in_a_block_and_in_a_sweep()
    {
        var port = new Port(ObjectId.NewId(), new(0, 1000), "top");
        var inside = new List<SheetObject> { port };
        Part(inside, "models:diode.va/diode", "N1", ["top", "0"], ("is", "{i0}"));
        var block = new Sheet(ObjectId.NewId(), "clamp").With(inside);
        _blocks.Add(block);
        _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), ".param i0=2e-14"));
        Part(_objects, "voltage", "V1", ["in", "0"], ("value", "0"));
        Part(_objects, "models:diode.va/diode", "N1", ["in", "0"]);
        Part(_objects, "sheet:" + block.Id, "X1", ["in"]);

        using var data = Results(await RunAsync(new DcSweep("V1", 0, 0.7, 0.1)));

        var (v, i, total) = (data.Plots[0].Scale!, data.Plots[0].Find("Ix(N1:a)")!, data.Plots[0].Find("I(V1)")!);
        for (var p = 0; p < data.Plots[0].PointCount; p++)
        {
            var expected = 1e-14 * (Math.Exp(v[p] / (1.380649e-23 * 300.15 / 1.602176634e-19)) - 1);
            Assert.Equal(expected, i[p], (Math.Abs(expected) * 1e-3) + 1e-11);
            Assert.Equal(3 * expected, -total[p], (Math.Abs(expected) * 3e-3) + 1e-11);
        }
    }

    [Fact]
    public async Task Parameters_step_and_the_model_is_compiled_once()
    {
        Part(_objects, "voltage", "V1", ["in", "0"], ("value", "1"));
        Part(_objects, "models:resistor.va/warm_resistor", "N1", ["in", "0"], ("r", "{rx}"));
        var steps = new ParameterSweep(SweepTargetKind.Parameter, "rx", SweepSpacing.List) { Values = [1e3, 2e3, 4e3] };
        using var data = Results(await RunAsync(new OperatingPoint(), p => p with { Profiles = [p.Profiles[0] with { Sweeps = [steps] }] }));

        Assert.Equal([1e-3, 0.5e-3, 0.25e-3], Enumerable.Range(0, data.Plots[0].PointCount).Select(p => Math.Round(data.Plots[0].Find("Ix(N1:p)")![p], 9)));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(_folder, "compiled"), "*.osdi"));
    }

    [Fact]
    public async Task A_model_of_the_project_gives_the_values()
    {
        Part(_objects, "voltage", "V1", ["in", "0"], ("value", "1"));
        Part(_objects, "models:resistor.va/warm_resistor", "N1", ["in", "0"], ("model", "triple"), ("r", "1k"));
        _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), ".model triple warm_resistor scale=3"));

        using var data = Results(await RunAsync(new OperatingPoint()));

        Assert.Equal(3e-3, data.Plots[0].Find("Ix(N1:p)")![0], 1e-9);
    }

    [Fact]
    public async Task A_mistake_in_the_source_has_its_file_and_line()
    {
        Write("resistor.va", Resistor.Replace("/ r;", "/ rr;", StringComparison.Ordinal));
        Part(_objects, "voltage", "V1", ["in", "0"], ("value", "1"));
        var part = Part(_objects, "models:resistor.va/warm_resistor", "N1", ["in", "0"]);

        var result = await RunAsync(new OperatingPoint());

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        var problem = Assert.Single(result.Diagnostics, d => d.Message.Contains("rr", StringComparison.Ordinal));
        Assert.StartsWith("resistor.va:12: ", problem.Message, StringComparison.Ordinal);
        Assert.Equal([part.Id], problem.Objects);
    }

    [Fact]
    public async Task A_model_of_a_project_waits_for_the_user()
    {
        Part(_objects, "voltage", "V1", ["in", "0"], ("value", "1"));
        Part(_objects, "models:resistor.va/warm_resistor", "N1", ["in", "0"]);
        var catalog = Catalog();
        var reference = ComponentRef.Parse("models:resistor.va/warm_resistor");
        var copy = ProjectParts.Copy(reference, catalog)!;
        Func<Project, Project> keep = p => p with { Schematic = p.Schematic with { Parts = [copy] } };

        var unasked = await RunAsync(new OperatingPoint(), keep);
        var asked = 0;
        var refused = await RunAsync(new OperatingPoint(), keep, Options(false));
        Assert.Equal([RunStatus.Failed, RunStatus.Cancelled], [unasked.Outcome.Status, refused.Outcome.Status]);
        Assert.False(Directory.Exists(Path.Combine(_folder, "compiled")));

        using var data = Results(await RunAsync(new OperatingPoint(), keep, Options(true)));
        using var again = Results(await RunAsync(new OperatingPoint(), keep));
        Assert.Equal(1e-3, again.Plots[0].Find("Ix(N1:p)")![0], 1e-9);
        Assert.Equal(2, asked);

        SimulationRunOptions Options(bool answer) => new(TimeSpan.FromMinutes(1))
        {
            AgreeToModels = (models, _) =>
            {
                asked++;
                Assert.Equal("warm_resistor", Assert.Single(models).Module);
                return ValueTask.FromResult(answer);
            },
        };
    }
}
