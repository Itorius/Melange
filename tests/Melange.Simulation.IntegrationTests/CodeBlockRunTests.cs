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

/// <summary>Builds code blocks with the installed C++ compiler and runs them in the installed ngspice. Skipped where one of them is not installed.</summary>
[Trait("Requires", "ngspice")]
public sealed class CodeBlockRunTests : IDisposable
{
    // The static variable would be shared if two blocks had one library.
    private const string Divider = """
        #include "melange.h"
        #include "parts/count.h"

        static int edges = 0;

        struct Divider : melange::Block
        {
            Input clk;
            Output out;
            Parameter by = 2;

            void changed() override
            {
                if (clk.rose() && next(edges) >= by) {
                    edges = 0;
                    out = !out;
                }
            }
        };
        """;

    private const string Adder = """
        #include "melange.h"

        struct Adder : melange::Block
        {
            InputBus<2> a;
            Input b;
            OutputBus<3> sum;

            void start() override { sum = 5; wakeAt(1.25e-6); }
            void changed() override { sum = time() < 1.25e-6 ? 5 : a + b; }
            void wake() override { sum = a + b; }
        };
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange integration é", Guid.NewGuid().ToString("N"));
    private readonly NgspiceBackend _backend = new();
    private readonly List<SheetObject> _objects = [];
    private readonly List<Sheet> _blocks = [];
    private int _x;
    private Application.Models.CodeBlocks _code = null!;
    private SimulatorInstallation? _installation;

    public CodeBlockRunTests()
    {
        Write("divider.cpp", Divider);
        Write("adder.cpp", Adder);
        Write("parts/count.h", "#pragma once\ninline int next(int& n) { return ++n; }\n");
    }

    private string Project => Path.Combine(_folder, "project");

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

    private void Write(string name, string text)
    {
        var path = ProjectStore.CodePath(Project, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static ComponentInstance NewPart(string kind, string name, int x, int y, params (string, string)[] properties) =>
        new(ObjectId.NewId(), ComponentRef.Parse(kind), name, new(x, y)) { Properties = PropertyBag.Create(properties) };

    /// <summary>A part with its pins on nets; "0" is ground.</summary>
    private ComponentInstance Part(List<SheetObject> sheet, string kind, string name, string[] nets, params (string, string)[] properties)
    {
        var part = NewPart(kind.Contains(':', StringComparison.Ordinal) ? kind : "melange-basic:" + kind, name, _x += 400, 0, properties);
        sheet.Add(part);
        var document = _blocks.Aggregate(SchematicDocument.Empty with { Code = ProjectStore.ReadCode(Project)! }, (d, b) => d.AddSheet(b));
        foreach (var (pin, net) in new BlockCatalog(LibraryCatalog.CreateBasic(), document).Find(part.Definition.ToString())!.Pins.DistinctBy(p => p.Position).Zip(nets).Where(p => p.Second.Length > 0))
        {
            var (x, y) = (_x + pin.Position.X, pin.Position.Y);
            sheet.Add(net == "0" ? NewPart("melange-basic:ground", $"G{_x}{pin.Name}", x, y) : new NetLabel(ObjectId.NewId(), new(x, y), net));
        }

        return part;
    }

    private ComponentInstance Part(string kind, string name, string[] nets, params (string, string)[] properties) => Part(_objects, kind, name, nets, properties);

    /// <summary>1 MHz, high in the second half of each period.</summary>
    private void Clock(string net = "clk") => Part("voltage", "V1", [net, "0"], ("value", "PULSE(0 5 500n 1n 1n 499n 1u)"));

    private async Task<RunResult> RunAsync(double stop = 10e-6, SimulationRunOptions? options = null, bool isTrusted = true, ParameterSweep? sweep = null)
    {
        var token = TestContext.Current.CancellationToken;
        var installation = _installation = (await _backend.DetectAsync(token)).FirstOrDefault();
        Assert.SkipWhen(installation is null, "ngspice is not installed.");
        _code ??= new(new CppCompiler(HostEnvironment.Current, null, Path.Combine(_folder, "compiled")), new ModelTrust(Path.Combine(_folder, "trusted.txt")));
        Assert.SkipWhen(await _code.Compiler.DetectAsync(token) is not { Problem: null }, "There is no C++ compiler.");
        if (isTrusted)
        {
            _code.Trust(Project);
        }

        var profile = new SimulationProfile("p", new Tran(new Time(stop)) { MaxStep = new Time(20e-9) }) { Sweeps = sweep is null ? [] : [sweep] };
        var project = new Project("test") { Schematic = _blocks.Aggregate(SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(_objects)), (d, b) => d.AddSheet(b)), Profiles = [profile] };
        ProjectStore.Save(project, Path.Combine(Project, "test.mproj"), withCode: false);
        var session = DocumentSession.Open(Path.Combine(Project, "test.mproj")).Session!;
        var result = await new SimulationService(new NetlistService(LibraryCatalog.CreateBasic()), null, null, _code)
            .RunAsync(session, "p", _backend, installation, options ?? new SimulationRunOptions(TimeSpan.FromMinutes(1)), cancellationToken: token);
        Assert.False(session.IsDirty);
        return result;
    }

    private static Plot Results(RunResult result)
    {
        Assert.True(result.Outcome.Succeeded, $"{result.Outcome.Message}\n{string.Join('\n', result.Diagnostics)}\n{result.Netlist.Artifact.Text}");
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity != Core.Diagnostics.DiagnosticSeverity.Info && d.Code != "erc.unconnected-pin");
        Assert.Empty(Directory.EnumerateFiles(result.Folder!.Path, "melange_code*"));
        return result.Dataset!.Plots[0];
    }

    private static double At(Plot plot, string vector, double time, int run = 0)
    {
        var (t, v) = (plot.Scale!, plot.Find(vector.Replace('[', '_').Replace(']', '_'))!);
        var points = Enumerable.Range(0, plot.PointCount).ToList();
        var starts = points.Where(p => p == 0 || t[p] < t[p - 1]).Append(plot.PointCount).ToList();
        return v[points[starts[run]..starts[run + 1]].MinBy(p => Math.Abs(t[p] - time))];
    }

    /// <summary>How often a voltage rises.</summary>
    private static int Edges(Plot plot, string vector, double level = 2.5)
    {
        var v = plot.Find(vector.Replace('[', '_').Replace(']', '_'))!;
        return Enumerable.Range(1, plot.PointCount - 1).Count(p => v[p - 1] < level && v[p] >= level);
    }

    [Fact]
    public async Task Blocks_with_one_source_have_their_own_state_and_others_have_another_source()
    {
        Clock("n[0]");
        Part("code:divider.cpp", "A1", ["n[0]", "n[1]"]);
        Part("code:divider.cpp", "A2", ["n[0]", "b"], ("by", "4"), ("logic_supply", "3"));
        Part("code:adder.cpp", "A3", ["n[1:0]", "", "s[2:0]"]);
        foreach (var net in new[] { "n[1]", "b", "s[0]", "s[1]", "s[2]" })
        {
            Part("resistor", "R" + net, [net, "0"], ("value", "1k"));
        }

        var plot = Results(await RunAsync(20e-6));

        Assert.Equal((5, 3), (Edges(plot, "V(n[1])"), Edges(plot, "V(b)", 1.5)));
        Assert.Equal(3, At(plot, "V(b)", 4.2e-6), 2);

        // 5 until it wakes up, and then the bus, whose higher net is a and whose lower one is the clock, and the input b, which is not connected.
        Assert.Equal(5, Sum(1.1e-6));
        Assert.Equal(0, Sum(1.35e-6));
        Assert.Equal(2, Sum(2.25e-6));
        Assert.Equal(3, Sum(2.75e-6));

        int Sum(double time) => Enumerable.Range(0, 3).Select(bit => At(plot, $"V(s[{bit}])", time) > 2.5 ? 1 << bit : 0).Sum();
    }

    [Fact]
    public async Task A_sheet_used_twice_has_two_blocks_each_with_its_state()
    {
        var inside = new List<SheetObject> { new Port(ObjectId.NewId(), new(0, 1000), "in"), new Port(ObjectId.NewId(), new(0, 1100), "out") };
        Part(inside, "code:divider.cpp", "A1", ["in", "mid"], ("by", "1"));
        Part(inside, "code:divider.cpp", "A2", ["mid", "out"], ("by", "1"));
        var sheet = new Sheet(ObjectId.NewId(), "by four").With(inside);
        _blocks.Add(sheet);
        Clock();
        Part("sheet:" + sheet.Id, "X1", ["clk", "a"]);
        Part("sheet:" + sheet.Id, "X2", ["a", "b"]);
        Part("code:divider.cpp", "A1", ["clk", "c"]);
        foreach (var net in new[] { "a", "b", "c" })
        {
            Part("resistor", "R" + net, [net, "0"], ("value", "1k"));
        }

        var plot = Results(await RunAsync(64e-6));

        // Each of the two in the sheet divides by 2.
        Assert.Equal((16, 4, 16), (Edges(plot, "V(a)"), Edges(plot, "V(b)"), Edges(plot, "V(c)")));
    }

    [Fact]
    public async Task A_parameter_can_be_an_expression_that_is_swept()
    {
        Clock();
        Part("code:divider.cpp", "A1", ["clk", "a"], ("by", "{2*k}"));
        Part("resistor", "R1", ["a", "0"], ("value", "1k"));
        _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), ".param k=1"));

        var result = await RunAsync(10e-6, sweep: new ParameterSweep(SweepTargetKind.Parameter, "k", SweepSpacing.List) { Values = [1, 2, 3] });
        if (_installation!.IsBefore(44))
        {
            Assert.Contains("needs ngspice 44 or later", result.Outcome.Message, StringComparison.Ordinal);
            return;
        }

        var plot = Results(result);

        foreach (var (run, by) in new[] { 2, 4, 6 }.Index())
        {
            Assert.Equal(0, At(plot, "V(a)", (by - 0.75) * 1e-6, run), 2);
            Assert.Equal(5, At(plot, "V(a)", (by - 0.25) * 1e-6, run), 2);
        }
    }

    /// <summary>A block and a comparator in a loop, where ngspice takes steps back that the block has already run.</summary>
    [Fact]
    public async Task A_step_that_is_taken_back_is_taken_back_in_the_block_too()
    {
        Write("counter.cpp", """
            #include "melange.h"
            struct Counter : melange::Block
            {
                Input sense;
                Output drive;
                OutputBus<8> count;
                int n = 0;
                void start() override { drive = 1; }
                void changed() override
                {
                    drive = !sense;
                    if (sense.rose()) { n++; count = n; }
                }
            };
            """);
        Part("code:counter.cpp", "A1", ["sense", "drive", "c[7:0]"]);
        Part("resistor", "R1", ["drive", "x"], ("value", "1k"));
        Part("capacitor", "C1", ["x", "0"], ("value", "1n"));
        Part("schmitt", "A2", ["x", "sense"]);
        foreach (var bit in Enumerable.Range(0, 5))
        {
            Part("resistor", $"RC{bit}", [$"c[{bit}]", "0"], ("value", "1k"));
        }

        Part("resistor", "R9", ["sense", "0"], ("value", "1k"));
        var plot = Results(await RunAsync(10e-6));

        var edges = Edges(plot, "V(sense)");
        Assert.InRange(edges, 5, 30);
        Assert.Equal(edges, Enumerable.Range(0, 5).Sum(bit => At(plot, $"V(c[{bit}])", 10e-6) > 2.5 ? 1 << bit : 0));
    }

    [Theory]
    [InlineData("*static_cast<volatile int*>(nullptr) = 1;", "used memory that is not its own")]
    [InlineData("throw std::runtime_error(\"too warm\");", "threw an exception: too warm")]
    [InlineData("std::abort();", "called abort")]
    public async Task Code_that_crashes_ends_the_run_with_a_message(string code, string message)
    {
        Write("bad.cpp", $$"""
            #include <cstdlib>
            #include <stdexcept>
            #include "melange.h"
            struct Bad : melange::Block
            {
                Input clk;
                Output out;
                void changed() override { if (time() > 2e-6) { {{code}} } }
            };
            """);
        Write("good.cpp", """
            #include "melange.h"
            struct Good : melange::Block
            {
                Input clk;
                Output out;
                void changed() override { out = !clk; }
            };
            """);
        Clock();
        var part = Part("code:bad.cpp", "A1", ["clk", "out"]);
        Part("code:good.cpp", "A2", ["clk", "other"]);

        var result = await RunAsync();

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        Assert.Equal($"The code block A1 (bad.cpp) {message}, so the run ended.", result.Outcome.Message);
        Assert.Equal([part.Id], Assert.Single(result.Diagnostics, d => d.Code == NgspiceCodes.CodeBlockFailed).Objects);
        Assert.Empty(Directory.EnumerateFiles(result.Folder!.Path, "melange_code*"));
    }

    [Fact]
    public async Task A_mistake_has_its_file_and_line_and_what_changed_is_built_again()
    {
        Clock();
        var part = Part("code:divider.cpp", "A1", ["clk", "a"]);
        Part("resistor", "R1", ["a", "0"], ("value", "1k"));
        Assert.Equal(5, Edges(Results(await RunAsync(20e-6)), "V(a)"));
        Assert.Single(Built());

        Write("parts/count.h", "#pragma once\ninline int next(int& n) { return n += 2 }\n");
        var failed = await RunAsync();
        var problem = Assert.Single(failed.Diagnostics, d => d.Code == Application.Models.CodeBlocks.NotBuiltCode);
        Assert.StartsWith("parts/count.h:2: ", problem.Message, StringComparison.Ordinal);
        Assert.Equal([part.Id], problem.Objects);

        // Each edge counts twice, so every one is enough.
        Write("parts/count.h", "#pragma once\ninline int next(int& n) { return n += 2; }\n");
        Assert.Equal(10, Edges(Results(await RunAsync(20e-6)), "V(a)"));
        Assert.Equal(2, Built().Length);

        string[] Built() => Directory.GetFiles(Path.Combine(_folder, "compiled"), "*.so");
    }

    [Fact]
    public async Task Code_of_a_project_waits_for_the_user()
    {
        Clock();
        Part("code:divider.cpp", "A1", ["clk", "a"]);
        var asked = 0;

        var unasked = await RunAsync(isTrusted: false);
        var refused = await RunAsync(options: Options(false), isTrusted: false);
        Assert.Equal([RunStatus.Failed, RunStatus.Cancelled], [unasked.Outcome.Status, refused.Outcome.Status]);
        Assert.All([unasked, refused], r => Assert.Contains(r.Diagnostics, d => d.Code == Application.Models.CodeBlocks.NotAllowedCode));
        Assert.False(Directory.Exists(Path.Combine(_folder, "compiled")));

        Results(await RunAsync(options: Options(true), isTrusted: false));
        Results(await RunAsync(isTrusted: false));
        Assert.Equal(2, asked);

        SimulationRunOptions Options(bool answer) => new(TimeSpan.FromMinutes(1))
        {
            AgreeToCode = (files, _) =>
            {
                asked++;
                Assert.Equal(["divider.cpp", "parts/count.h"], files);
                return ValueTask.FromResult(answer);
            },
        };
    }
}
