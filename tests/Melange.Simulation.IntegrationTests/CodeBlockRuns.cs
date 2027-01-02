using Melange.Analysis;
using Melange.Application;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Results;
using Melange.Schematic;
using Melange.Simulation.CodeBlocks;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>A project with code blocks in a folder of its own, for tests that run it in the installed ngspice.</summary>
public abstract class CodeBlockRuns : IDisposable
{
    protected string Folder { get; } = Path.Combine(Path.GetTempPath(), "melange integration é", Guid.NewGuid().ToString("N"));
    private readonly NgspiceBackend _backend = new();
    protected List<SheetObject> Objects { get; } = [];
    protected List<Sheet> Blocks { get; } = [];
    private int _x;
    private Application.Models.CodeBlocks _code = null!;

    protected SimulatorInstallation? Installation { get; private set; }

    /// <summary>Where the built blocks are kept.</summary>
    protected virtual string Compiled => Path.Combine(Folder, "compiled");

    protected virtual bool NeedsVerilator => false;

    protected string Project => Path.Combine(Folder, "project");

    public void Dispose()
    {
        for (var tries = 1; Directory.Exists(Folder); tries++)
        {
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (Exception e) when (tries < 40 && e is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50);
            }
        }
    }

    protected void Write(string name, string text)
    {
        var path = ProjectStore.CodePath(Project, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    protected static ComponentInstance NewPart(string kind, string name, int x, int y, params (string, string)[] properties) =>
        new(ObjectId.NewId(), ComponentRef.Parse(kind), name, new(x, y)) { Properties = PropertyBag.Create(properties) };

    /// <summary>A part with its pins on nets; "0" is ground.</summary>
    protected ComponentInstance Part(List<SheetObject> sheet, string kind, string name, string[] nets, params (string, string)[] properties)
    {
        var part = NewPart(kind.Contains(':', StringComparison.Ordinal) ? kind : "melange-basic:" + kind, name, _x += 400, 0, properties);
        sheet.Add(part);
        var document = Blocks.Aggregate(SchematicDocument.Empty with { Code = ProjectStore.ReadCode(Project)! }, (d, b) => d.AddSheet(b));
        foreach (var (pin, net) in new BlockCatalog(LibraryCatalog.CreateBasic(), document).Find(part.Definition.ToString())!.For(part.Properties)!.Pins.DistinctBy(p => p.Position).Zip(nets).Where(p => p.Second.Length > 0))
        {
            var (x, y) = (_x + pin.Position.X, pin.Position.Y);
            sheet.Add(net == "0" ? NewPart("melange-basic:ground", $"G{_x}{pin.Name}", x, y) : new NetLabel(ObjectId.NewId(), new(x, y), net));
        }

        return part;
    }

    protected ComponentInstance Part(string kind, string name, string[] nets, params (string, string)[] properties) => Part(Objects, kind, name, nets, properties);

    /// <summary>1 MHz, high in the second half of each period.</summary>
    protected void Clock(string net = "clk") => Part("voltage", "V1", [net, "0"], ("value", "PULSE(0 5 500n 1n 1n 499n 1u)"));

    protected async Task<RunResult> RunAsync(double stop = 10e-6, SimulationRunOptions? options = null, bool isTrusted = true, ParameterSweep? sweep = null)
    {
        var token = TestContext.Current.CancellationToken;
        var installation = Installation = (await _backend.DetectAsync(token)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "ngspice is not installed.");
        _code ??= new(new CppCompiler(HostEnvironment.Current, null, Compiled), new ModelTrust(Path.Combine(Folder, "trusted.txt")));
        Assert.SkipWhen(await _code.Compiler.DetectAsync(token) is not { Problem: null }, "There is no C++ compiler.");
        Assert.SkipWhen(NeedsVerilator && await _code.Verilator.DetectAsync(token) is not { Problem: null }, "There is no Verilator.");
        if (isTrusted)
        {
            _code.Trust(Project);
        }

        var profile = new SimulationProfile("p", new Tran(new Time(stop)) { MaxStep = new Time(20e-9) }) { Sweeps = sweep is null ? [] : [sweep] };
        var project = new Project("test") { Schematic = Blocks.Aggregate(SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(Objects)), (d, b) => d.AddSheet(b)), Profiles = [profile] };
        ProjectStore.Save(project, Path.Combine(Project, "test.mproj"), withCode: false);
        var session = DocumentSession.Open(Path.Combine(Project, "test.mproj")).Session!;
        var result = await new SimulationService(new NetlistService(LibraryCatalog.CreateBasic()), null, null, _code)
            .RunAsync(session, "p", _backend, installation, options ?? new SimulationRunOptions(TimeSpan.FromMinutes(1)), cancellationToken: token);
        Assert.False(session.IsDirty);
        return result;
    }

    protected static Plot Results(RunResult result)
    {
        Assert.True(result.Outcome.Succeeded, $"{result.Outcome.Message}\n{string.Join('\n', result.Diagnostics)}\n{result.Netlist.Artifact.Text}");
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity != Core.Diagnostics.DiagnosticSeverity.Info && d.Code != "erc.unconnected-pin");
        Assert.Empty(Directory.EnumerateFiles(result.Folder!.Path, "melange_code*"));
        return result.Dataset!.Plots[0];
    }

    protected static double At(Plot plot, string vector, double time, int run = 0)
    {
        var (t, v) = (plot.Scale!, plot.Find(vector.Replace('[', '_').Replace(']', '_'))!);
        var points = Enumerable.Range(0, plot.PointCount).ToList();
        var starts = points.Where(p => p == 0 || t[p] < t[p - 1]).Append(plot.PointCount).ToList();
        return v[points[starts[run]..starts[run + 1]].MinBy(p => Math.Abs(t[p] - time))];
    }

    /// <summary>How often a voltage rises.</summary>
    protected static int Edges(Plot plot, string vector, double level = 2.5)
    {
        var v = plot.Find(vector.Replace('[', '_').Replace(']', '_'))!;
        return Enumerable.Range(1, plot.PointCount - 1).Count(p => v[p - 1] < level && v[p] >= level);
    }
}
