using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.IO;
using Melange.Library.CodeBlocks;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulation;
using Melange.Simulation.CodeBlocks;

namespace Melange.Application.Tests;

/// <summary>The sources of code blocks in a project, and what is asked before they are built.</summary>
public sealed class CodeBlocksTests : IDisposable
{
    private const string Gate = "#include \"melange.h\"\nstruct Gate : melange::Block { Input a; Input b; Output q; };";

    private readonly string _root = Directory.CreateTempSubdirectory("melange-code-").FullName;
    private readonly ObjectId _sheet = ObjectId.NewId();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string name) => Path.Combine(_root, name);

    private DocumentSession New(string folder = "one")
    {
        var session = DocumentSession.New(new Project("test") { Schematic = SchematicDocument.Empty.AddSheet(new Sheet(_sheet, "Main")) });
        session.Save(Path.Combine(Folder(folder), "test.mproj"));
        return session;
    }

    private static ComponentInstance Part(string file, string name = "A1") => new(ObjectId.NewId(), new ComponentRef(ComponentRef.CodeSource, file), name, GridPoint.Origin);

    private static IEnumerable<string> Names(DocumentSession session) => session.Schematic.Code.Select(f => f.Name);

    [Fact]
    public void Sources_are_files_of_the_project_that_others_change()
    {
        var session = New();
        session.WriteCode(new("gate.cpp", Gate), new("parts/a.h", "x"));
        Assert.Equal(["gate.cpp", "parts/a.h"], Names(session));
        Assert.False(session.IsDirty);
        Assert.Equal(CodeBlock.Header, File.ReadAllText(ProjectStore.CodePath(Folder("one"), "melange.h")).ReplaceLineEndings("\n"));

        var part = Part("gate.cpp");
        session.Execute(new AddObjects(_sheet, [part]));
        File.WriteAllText(ProjectStore.CodePath(Folder("one"), "gate.cpp"), Gate + "\n// more");
        session.RereadCode();
        Assert.EndsWith("more", session.Schematic.Code[0].Text, StringComparison.Ordinal);

        // Undo is about the sheets, and leaves the files.
        Assert.True(session.Undo());
        Assert.Empty(session.Schematic.Sheets[0].Components);
        Assert.EndsWith("more", session.Schematic.Code[0].Text, StringComparison.Ordinal);
        Assert.True(session.Redo());
        Assert.False(session.Redo());
        Assert.EndsWith("more", session.Schematic.Code[0].Text, StringComparison.Ordinal);

        session.Save();
        Assert.EndsWith("more", File.ReadAllText(ProjectStore.CodePath(Folder("one"), "gate.cpp")), StringComparison.Ordinal);
        var opened = DocumentSession.Open(session.Path!).Session!;
        Assert.Equal(session.Schematic.Code, opened.Schematic.Code);
        Assert.NotNull(BlockCatalog.For(LibraryCatalog.CreateBasic(), opened.Schematic).Find("code:gate.cpp"));
    }

    [Fact]
    public void A_project_saved_elsewhere_takes_its_sources_along()
    {
        var session = New();
        session.WriteCode(new CodeFile("gate.cpp", Gate));
        session.Save(Path.Combine(Folder("two"), "test.mproj"));

        Assert.Equal(Gate, File.ReadAllText(ProjectStore.CodePath(Folder("two"), "gate.cpp")));
        Assert.True(File.Exists(ProjectStore.CodePath(Folder("two"), "melange.h")));
        Assert.Equal(["gate.cpp"], Names(session));
    }

    [Fact]
    public void A_source_with_other_pins_says_which_connections_are_lost()
    {
        var session = New();
        session.WriteCode(new CodeFile("gate.cpp", Gate));
        var (joined, loose) = (Part("gate.cpp"), Part("gate.cpp", "A2") with { Position = new(5000, 0) });
        var pins = BlockCatalog.For(LibraryCatalog.CreateBasic(), session.Schematic).Find("code:gate.cpp")!.Pins;
        session.Execute(new AddObjects(_sheet, [joined, loose, .. pins.Select(p => new NetLabel(ObjectId.NewId(), p.Position, "n" + p.Name))]));
        var before = session.Schematic;

        // The new input is above b, which moves down. The output stays where it is.
        session.WriteCode(new CodeFile("gate.cpp", Gate.Replace("Input b;", "Input c; Input b;", StringComparison.Ordinal)));
        var moved = Assert.Single(CodeBlockChanges.Find(before, session.Schematic, LibraryCatalog.CreateBasic()));
        Assert.Equal(joined.Id, moved.Component.Id);
        Assert.Equal(["b"], moved.Pins);

        before = session.Schematic;
        session.WriteCode(new CodeFile("gate.cpp", "no block"));
        Assert.Equal(["a", "c", "q"], Assert.Single(CodeBlockChanges.Find(before, session.Schematic, LibraryCatalog.CreateBasic())).Pins);
    }

    [Fact]
    public void A_Verilog_block_loses_what_it_had_on_a_bus_of_its_own_width()
    {
        var session = New();
        const string Counter = "module counter #(parameter W = 2) (input clk, output [W-1:0] q, output done); endmodule";
        session.WriteCode(new CodeFile("counter.v", Counter));
        var part = Part("counter.v") with { Properties = PropertyBag.Create(("W", "3")) };
        var pins = BlockCatalog.For(LibraryCatalog.CreateBasic(), session.Schematic).Find("code:counter.v")!.For(part.Properties)!.Pins;
        Assert.Equal(["clk", "q[2]", "q[1]", "q[0]", "done"], pins.Select(p => p.Name));
        session.Execute(new AddObjects(_sheet, [part, .. pins.Where(p => p.Bus is null).Select(p => new NetLabel(ObjectId.NewId(), p.Position, "n" + p.Name))]));
        var before = session.Schematic;

        session.WriteCode(new CodeFile("counter.v", Counter.Replace("output done", "output more, done", StringComparison.Ordinal)));

        Assert.Equal(["done"], Assert.Single(CodeBlockChanges.Find(before, session.Schematic, LibraryCatalog.CreateBasic())).Pins);
    }

    [Fact]
    public async Task Without_Verilator_only_the_blocks_in_Verilog_say_so()
    {
        var compiler = new CppCompiler(HostEnvironment.Current, null, Folder("compiled"));
        Assert.SkipWhen(await compiler.DetectAsync(TestContext.Current.CancellationToken) is not { Problem: null }, "There is no C++ compiler.");
        var code = new Models.CodeBlocks(compiler, new ModelTrust(Path.Combine(_root, "trusted.txt")), new Verilator(new HostEnvironment(HostOs.Linux, _ => false, _ => false, null, null, null, null, null, _ => null)));
        code.Trust(Folder("one"));
        CodeBlockUse[] uses = [.. new[] { ("gate.cpp", Gate), ("m.v", "module m(input a); endmodule") }.Select(f => new CodeBlockUse(CodeBlock.Read(new(f.Item1, f.Item2), [])!, ObjectId.NewId(), "A1", "x.so", []))];

        var problem = Assert.Single((await code.PrepareAsync(uses, Folder("one"), new SimulationRunOptions(), null, TestContext.Current.CancellationToken)).Problems);

        Assert.Equal(Models.CodeBlocks.NoVerilatorCode, problem.Code);
        Assert.Equal([uses[1].Part], problem.Objects);
    }

    /// <summary>On a computer without a compiler, so that nothing can be built.</summary>
    private Models.CodeBlocks Code() => new(
        new CppCompiler(new HostEnvironment(HostOs.Linux, _ => false, _ => false, null, null, null, null, null, _ => null), null, Folder("compiled")), new ModelTrust(Path.Combine(_root, "trusted.txt")));

    [Fact]
    public async Task A_project_folder_is_asked_about_once()
    {
        var token = TestContext.Current.CancellationToken;
        var use = new CodeBlockUse(CodeBlock.Read(new("gate.cpp", Gate), [])!, ObjectId.NewId(), "A1", "melange_code_1.so", []);
        var asked = 0;
        Task<PreparedCode> Prepare(string folder, bool? answer) => Code().PrepareAsync([use], Folder(folder), new SimulationRunOptions
        {
            AgreeToCode = answer is { } yes ? (files, _) => ValueTask.FromResult(asked++ >= 0 && files is ["gate.cpp"] && yes) : null,
        }, null, token);

        var (unasked, refused) = (await Prepare("one", null), await Prepare("one", false));
        Assert.Equal((Models.CodeBlocks.NotAllowedCode, false), (Assert.Single(unasked.Problems).Code, unasked.IsCancelled));
        Assert.Equal((Models.CodeBlocks.NotAllowedCode, true), (Assert.Single(refused.Problems).Code, refused.IsCancelled));

        Assert.Equal(Models.CodeBlocks.NoCompilerCode, Assert.Single((await Prepare("one", true)).Problems).Code);
        Assert.Equal(Models.CodeBlocks.NoCompilerCode, Assert.Single((await Prepare("one" + Path.DirectorySeparatorChar, null)).Problems).Code);
        Assert.Equal(Models.CodeBlocks.NotAllowedCode, Assert.Single((await Prepare("two", null)).Problems).Code);
        Assert.Equal(2, asked);
    }
}
