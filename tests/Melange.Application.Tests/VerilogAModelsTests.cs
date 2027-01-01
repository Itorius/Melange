using System.Runtime.InteropServices;
using Melange.Analysis;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.VerilogA;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Simulation;
using Melange.Simulation.VerilogA;
using Melange.Simulators.LTspice;

namespace Melange.Application.Tests;

public sealed class VerilogAModelsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("melange-verilog-a-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Fixture(string name) => Path.Combine(Repository(), "tests", "fixtures", "osdi", name);

    private static string Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "Melange.slnx")))
        {
            folder = folder.Parent;
        }

        return folder.FullName;
    }

    private string Trusted => Path.Combine(_root, "state", "trusted.txt");

    /// <summary>On a computer without OpenVAF, so that nothing can be compiled.</summary>
    private VerilogAModels Models() => new(
        new OpenVafCompiler(new HostEnvironment(HostOs.Linux, _ => false, _ => false, null, null, null, null, null, _ => null), Path.Combine(_root, "compiled")), new ModelTrust(Trusted));

    private static VerilogAModel Source(string text, bool isFromProject = true) => VerilogAModel.FromSource("m", [new("m.va", text)]) with { IsFromProject = isFromProject };

    private static VerilogAUse Use(VerilogAModel model, int pins = 2) => new(model, ObjectId.NewId(), "N1", pins);

    private static SimulationRunOptions Answer(Func<bool> answer) => new() { AgreeToModels = (_, _) => ValueTask.FromResult(answer()) };

    private static Task<PreparedModels> Prepare(VerilogAModels models, SimulationRunOptions options, params VerilogAUse[] uses) =>
        models.PrepareAsync(uses, options, null, TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_model_of_a_project_is_asked_about_once_for_its_content()
    {
        var asked = 0;
        var yes = Answer(() => ++asked > 0);
        var use = Use(Source("one"));

        var unasked = await Prepare(Models(), new SimulationRunOptions(), use);
        Assert.Equal((VerilogAModels.NotAllowedCode, false), (Assert.Single(unasked.Problems).Code, unasked.IsCancelled));
        Assert.Equal([use.Part], unasked.Problems[0].Objects);

        var refused = await Prepare(Models(), Answer(() => false), use);
        Assert.Equal((VerilogAModels.NotAllowedCode, true), (Assert.Single(refused.Problems).Code, refused.IsCancelled));
        Assert.False(File.Exists(Trusted));

        // Agreed: it goes on to the compiler, which is missing here.
        Assert.Equal(VerilogAModels.NotCompiledCode, Assert.Single((await Prepare(Models(), yes, use, use)).Problems).Code);
        Assert.Equal(VerilogAModels.NotCompiledCode, Assert.Single((await Prepare(Models(), new SimulationRunOptions(), use)).Problems).Code);
        Assert.Equal(1, asked);

        await Prepare(Models(), yes, Use(Source("two")));
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task The_users_own_model_needs_no_question_also_as_a_copy_in_a_project()
    {
        Assert.Equal(VerilogAModels.NotCompiledCode, Assert.Single((await Prepare(Models(), new SimulationRunOptions(), Use(Source("mine", isFromProject: false)))).Problems).Code);
        Assert.Equal(VerilogAModels.NotCompiledCode, Assert.Single((await Prepare(Models(), new SimulationRunOptions(), Use(Source("mine")))).Problems).Code);
    }

    [Fact]
    public async Task A_compiled_model_has_to_fit_this_computer_and_the_part()
    {
        Assert.SkipUnless(RuntimeInformation.ProcessArchitecture == Architecture.X64 && !OperatingSystem.IsMacOS(), "There is no compiled model for this computer.");
        var (here, there) = OperatingSystem.IsWindows() ? ("windows-x64.osdi", "linux-x64.osdi") : ("linux-x64.osdi", "windows-x64.osdi");
        static VerilogAUse Compiled(string name, string module = "test_resistor", int pins = 2) => Use(VerilogAModel.FromCompiled(module, Fixture(name), name), pins);
        static async Task<string> ProblemOf(VerilogAModels models, VerilogAUse use) => Assert.Single((await Prepare(models, new SimulationRunOptions(), use)).Problems).Message;

        var fits = await Prepare(Models(), new SimulationRunOptions(), Compiled(here), Compiled(here));
        Assert.Empty(fits.Problems);
        Assert.Equal([Fixture(here)], fits.Paths);
        Assert.Contains($"is for {(OperatingSystem.IsWindows() ? "Linux" : "Windows")} on x64, not for this computer", await ProblemOf(Models(), Compiled(there)), StringComparison.Ordinal);
        Assert.Contains("no longer has a module other", await ProblemOf(Models(), Compiled(here, "other")), StringComparison.Ordinal);
        Assert.Contains("now has 2 pins, and N1 has 3", await ProblemOf(Models(), Compiled(here, pins: 3)), StringComparison.Ordinal);

        var import = ImportedModels.Check(Fixture(there));
        Assert.Empty(import.Parts);
        Assert.Contains("It is compiled for", Assert.Single(import.Problems), StringComparison.Ordinal);
        Assert.Equal("test_resistor", Assert.Single(ImportedModels.Check(Fixture(here)).Parts).Name.Split('/')[1]);
    }

    [Fact]
    public void A_Verilog_A_file_becomes_a_part_that_LTspice_cannot_run()
    {
        var file = Path.Combine(_root, "res.va");
        File.WriteAllText(file, File.ReadAllText(Fixture("test_resistor.va")));
        var check = ImportedModels.Check(file);
        Assert.Empty(check.Problems);
        Assert.Equal("res.va/test_resistor", Assert.Single(check.Parts).Name);

        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new ImportedModels([file]));
        var part = catalog.Find("models:res.va/test_resistor")!;
        Assert.Equal("Resistor with a temperature coefficient", part.Description);
        Assert.Equal(["model", "r", "m", "tc1", "kind", "maker"], part.Parameters.Select(p => p.Name));
        Assert.Equal("1k", part.Parameters.Single(p => p.Name == "r").Inherited);
        Assert.False(part.VerilogA!.IsFromProject);

        // Whoever writes a model changes it between runs.
        File.AppendAllText(file, "// more\n");
        Assert.NotEqual(part.VerilogA.Hash, part.VerilogA.Current().Hash);

        var instance = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("models:res.va/test_resistor"), "N1", new GridPoint(0, 0));
        var sheet = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With([instance]));
        var netlist = new NetlistService(catalog).Netlist(sheet, new SimulationProfile("Run", new OperatingPoint()), new LTspiceDialect(), "test");
        Assert.Contains(netlist.Diagnostics, d => d.IsError && d.Code == LTspiceDialect.NeedsNgspiceCode && d.Objects.Contains(instance.Id));

        // A project can keep it, with its source.
        Assert.Equal("res.va", PartFile.Read(ProjectParts.Copy(instance.Definition, catalog)!.Text).Part!.Definition.VerilogA!.Files.Single().Name);
    }

    [Fact]
    public void A_file_with_a_mistake_in_it_is_told_at_once()
    {
        var file = Path.Combine(_root, "res.va");
        File.WriteAllText(file, "`include \"gone.va\"\nmodule a; endmodule\nmodule b(p); parameter real x[0:1] = '{1, 2}; endmodule");

        Assert.Equal(
            ["It includes gone.va, which is not there. It will not compile without.", "a was left out: it has no pins.", "Melange can't set x of b, which keeps its default."],
            ImportedModels.Check(file).Problems);
    }
}
