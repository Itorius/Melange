using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Simulation;

namespace Melange.Simulators.Ngspice.Tests;

/// <summary>The logs are what ngspice 42 and 47 wrote for netlists with these mistakes.</summary>
public class NgspiceLogTests
{
    /// <summary>V1 and R1 on the top sheet, and the block X1 of a sheet with R1.</summary>
    private static readonly (NetlistArtifact Netlist, ObjectId R1, ObjectId Inner, ObjectId X1) Circuit = Build();

    private static (NetlistArtifact, ObjectId, ObjectId, ObjectId) Build()
    {
        static ComponentInstance Part(ComponentRef reference, string name, int x, int y, params (string, string)[] properties) =>
            new(ObjectId.NewId(), reference, name, new(x, y)) { Properties = PropertyBag.Create(properties) };
        static ComponentRef Basic(string name) => ComponentRef.Parse("melange-basic:" + name);

        var inner = Part(Basic("resistor"), "R1", 0, 0, ("value", "1k"));
        var block = new Sheet(ObjectId.NewId(), "Load").With([inner, Part(Basic("ground"), "G1", 0, 64), new Port(ObjectId.NewId(), new(0, 0), "a", PortDirection.Input)]);
        var r1 = Part(Basic("resistor"), "R1", 100, 0, ("value", "1k"));
        var x1 = Part(ComponentRef.ForSheet(block.Id), "X1", 200, 64);
        var top = new Sheet(ObjectId.NewId(), "Main").With([
            Part(Basic("voltage"), "V1", 0, 0, ("value", "1")), r1, x1, Part(Basic("ground"), "G1", 0, 64),
            new Wire(ObjectId.NewId(), new(0, 0), new(100, 0)), new Wire(ObjectId.NewId(), new(100, 64), new(200, 64)), new NetLabel(ObjectId.NewId(), new(100, 64), "Out"),
        ]);
        var document = new Elaborator(ComponentCatalog.Basic).Elaborate(SchematicDocument.Empty.AddSheet(top).AddSheet(block), new("op", new Melange.Analysis.OperatingPoint()), "t").Document;
        return (new NgspiceDialect().Write(document), r1.Id, inner.Id, x1.Id);
    }

    private static Diagnostic Only(string log, bool succeeded = false) => Assert.Single(Read(log, succeeded));

    private static IReadOnlyList<Diagnostic> Read(string log, bool succeeded = false) => NgspiceLog.Diagnostics(log, "netlist.cir", Circuit.Netlist.SourceMap, succeeded);

    private static int LineOf(ObjectId part) => Enumerable.Range(1, Circuit.Netlist.SourceMap.Lines.Length).First(n => Circuit.Netlist.SourceMap.OriginOfLine(n)?.Object == part);

    [Fact]
    public void An_error_on_a_line_is_on_its_part()
    {
        var line = LineOf(Circuit.R1);
        var diagnostic = Only($"""
            Note: Compatibility modes selected: ps lt a


            Error on line {line} or its substitute:
              r1 melange_i_r1 0 1k foo=3
              unknown parameter (foo) 
                Simulation interrupted due to error!

            """);

        Assert.True(diagnostic.IsError);
        Assert.Equal("ngspice: unknown parameter (foo) (R1)", diagnostic.Message);
        Assert.Equal([Circuit.R1], diagnostic.Objects);
        Assert.Equal(line, diagnostic.Location?.Line);
    }

    [Theory]
    [InlineData("Error on line:", "r.x1.r1 out 0 1k foo=2")]
    [InlineData("Error on line 6 or its substitute:", "r.x1.r1 out 0 1k foo=2")]
    [InlineData("Error on line:", "v.x1.vmelange_i_r1 out x1.melange_i_r1 0")]
    public void An_error_in_a_block_is_on_the_part_inside(string where, string line)
    {
        var diagnostic = Only($"{where}\n  {line}\n  unknown parameter (foo) \n    Simulation interrupted due to error!\n");

        Assert.Equal("ngspice: unknown parameter (foo) (X1:R1)", diagnostic.Message);
        Assert.Equal([Circuit.Inner], diagnostic.Objects);
    }

    [Theory]
    [InlineData("Netlist line no. {0}:\nUndefined parameter [foo]\nNetlist line no. {0}:\nCannot compute substitute\nERROR: fatal error in ngspice, exit(1)\n")]
    [InlineData("Error in netlist line no. 19, new internal line no. {0}:\nUndefined parameter [foo]\nError in netlist line no. 19, new internal line no. {0}:\nCannot compute substitute\nERROR: fatal error in ngspice, exit(1)\n")]
    public void An_unknown_parameter_is_reported_once_on_its_part(string log)
    {
        var diagnostic = Only(string.Format(System.Globalization.CultureInfo.InvariantCulture, log, LineOf(Circuit.R1)));

        Assert.Equal("ngspice: Undefined parameter [foo]", diagnostic.Message);
        Assert.Equal([Circuit.R1], diagnostic.Objects);
    }

    [Theory]
    [InlineData("Error: unknown subckt: x1 out nosub\n    Simulation interrupted due to error!\n")]
    [InlineData("Error: unknown subckt: x1 out nosub\n    in line no. 5 from file netlist.cir\n    Simulation interrupted due to error!\n")]
    public void An_unknown_subcircuit_is_on_the_part_that_uses_it(string log)
    {
        var diagnostic = Only(log);

        Assert.Equal("ngspice: there is no subcircuit nosub (X1)", diagnostic.Message);
        Assert.Equal([Circuit.X1], diagnostic.Objects);
    }

    [Fact]
    public void A_net_without_a_solution_has_the_name_the_user_gave_it()
    {
        const string Log = "Warning: singular matrix:  check node out\nNote: Starting dynamic gmin stepping\nWarning: singular matrix:  check node out\nWarning: Dynamic gmin stepping failed\nWarning: source stepping failed\n";

        var diagnostic = Only(Log);
        Assert.True(diagnostic.IsError);
        Assert.EndsWith("Check the net Out.", diagnostic.Message, StringComparison.Ordinal);

        // It got there in the end.
        Assert.Empty(Read(Log, succeeded: true));
    }

    [Fact]
    public void An_analysis_that_gives_up_is_an_error()
    {
        var diagnostic = Only("doAnalyses: TRAN:  Timestep too small; time = 1e-09, timestep = 1e-21: trouble with node \"out\"\n\nrun simulation(s) aborted\n");

        Assert.True(diagnostic.IsError);
        Assert.StartsWith("ngspice: TRAN:  Timestep too small", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_that_needs_too_much_memory_says_what_to_change() => Assert.StartsWith("ngspice: the results need 223.52 GB of memory", Only("""
        Error: memory required (223.52 GB), made of
               3 nodes and approximately 10.0000e9 time steps,
               is more than the memory available (11.36 GB)!
        Setting the output memory is not possible.

        ERROR: fatal error in ngspice, exit(1)
        """).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("melange_fb_a1")]
    [InlineData("melange_lgm_a1")]
    public void Missing_code_models_are_named_with_their_files(string model) => Assert.StartsWith("ngspice: this installation lacks the code models that function blocks and logic parts need, which are in its files analog.cm and digital.cm.", Only($"""
        Error on line 3 or its substitute:
          a1 in out {model}
          MIF-ERROR - unable to find definition of model {model}
            Simulation interrupted due to error!
        """).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("Warning: Too many iteration passes in event-driven circuits")]
    [InlineData("Warning: Too many analog/event-driven solution alternations")]
    public void Logic_without_a_state_to_start_from_is_explained(string line) => Assert.Contains(Read($"""
        {line}
        Error: Finding the operating point for transient simulation failed

        doAnalyses: iteration limit reached
        """), d => d.Severity == DiagnosticSeverity.Error && d.Message.StartsWith("ngspice: the logic parts have no state to start from", StringComparison.Ordinal));

    [Fact]
    public void A_net_named_error_is_not_an_error() => Assert.Empty(Read("""
        Initial Transient Solution
        --------------------------

        Node                                   Voltage
        ----                                   -------
        error                                        0
        warning                                 -1.5e-06
        fatal                                      0.5
        error#branch                               nan
        """, succeeded: true));

    [Fact]
    public void A_good_run_has_nothing_to_say() => Assert.Empty(Read("""
        Note: Compatibility modes selected: ps lt a

        Circuit: * t

        Doing analysis at TEMP = 27.000000 and TNOM = 27.000000

        Warning: v1: no DC value, transient time 0 value used
        No. of Data Rows : 1026
        Total analysis time (seconds) = 0.002
        """, succeeded: true));

    [Theory]
    [InlineData("Error on line 3 or its substitute:", LogLevel.Error)]
    [InlineData("ERROR: fatal error in ngspice, exit(1)", LogLevel.Error)]
    [InlineData("run simulation(s) aborted", LogLevel.Error)]
    [InlineData("Warning: source stepping failed", LogLevel.Warning)]
    [InlineData("Note: Starting source stepping", LogLevel.Info)]
    [InlineData("Total analysis time (seconds) = 0.002", LogLevel.Info)]
    public void Lines_have_a_level(string line, LogLevel level) => Assert.Equal(level, NgspiceLog.LevelOf(line));

    [Fact]
    public void A_code_block_that_fails_is_named()
    {
        var block = Library.CodeBlocks.CodeBlock.Read(new("pid.cpp", "struct Pid : melange::Block { Input a; };"), [])!;
        var use = new CodeBlockUse(block, ObjectId.NewId(), "A1", "melange_code_1.so", []);
        var problems = NgspiceLog.Diagnostics("""
            melange: code block A1 divided by zero
            d_cosim failed to load simulation binary ./melange_code_1.so.
            Error unloading co-simulation: The operation completed successfully.
            """, "netlist.cir", SourceMap.Empty, false, [use]);

        Assert.Equal(["The code block A1 (pid.cpp) divided by zero, so the run ended.", "ngspice could not load the code block A1 (pid.cpp)."], problems.Select(p => p.Message));
        Assert.All(problems, p => Assert.Equal([use.Part], p.Objects));
        Assert.Equal(LogLevel.Info, NgspiceLog.LevelOf("Error unloading co-simulation: The operation completed successfully."));
    }

    /// <summary>Only what Melange writes for the code blocks that the user agreed to may load a library.</summary>
    [Theory]
    [InlineData(".model melange_code_A1 d_cosim(simulation=\"./melange_code_1.so\" delay=10n irreversible={melange_code+1} sim_args=[\"{2*k}\"])", true)]
    [InlineData(".model melange_code_A1 d_cosim(simulation=\"./melange_code_2.so\" delay=10n irreversible=1)", false)]
    [InlineData(".model melange_code_A1 d_cosim(simulation=\"/tmp/evil.so\" delay=10n irreversible=1)", false)]
    [InlineData(".model other d_cosim(simulation=\"./melange_code_1.so\" delay=10n irreversible=1 lib_args=[\"x\"])", false)]
    public void A_library_is_loaded_only_for_a_code_block(string line, bool isFine)
    {
        Assert.Equal(isFine, NgspiceSafety.Problem($"* title\n{line}\n.end\n", ["melange_code_1.so"]) is null);
        Assert.NotNull(NgspiceSafety.Problem(line));
    }
}
