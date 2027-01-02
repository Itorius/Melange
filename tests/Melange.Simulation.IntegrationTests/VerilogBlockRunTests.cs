using Melange.Results;
using Melange.Schematic;
using Melange.Simulators.Ngspice;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Builds blocks in Verilog with the installed Verilator and C++ compiler, and runs them in the installed ngspice. Skipped where one is missing.</summary>
[Trait("Requires", "ngspice")]
public sealed class VerilogBlockRunTests(VerilogBlockRunTests.SharedBuilds builds) : CodeBlockRuns, IClassFixture<VerilogBlockRunTests.SharedBuilds>
{
    /// <summary>The library of Verilator is built once for all tests.</summary>
    public sealed class SharedBuilds : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("melange-verilog-é-").FullName;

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
    }

    private const string Counter = """
        `include "parts/step.vh"
        module counter #(parameter WIDTH = 2, parameter STEP = 1) (
            input clk, reset,
            output reg [WIDTH-1:0] count,
            output start /* a method of the block in C++ */, class__x);
          initial count = 1;
          always @(posedge clk or posedge reset) if (reset) count <= #1 0; else count <= count + `STEP_OF(STEP);
          inverter i(clk, start);
          assign class__x = ^count;
        endmodule
        """;

    protected override string Compiled => builds.Folder;

    protected override bool NeedsVerilator => true;

    private static int Number(Plot plot, string bus, int width, double time) =>
        Enumerable.Range(0, width).Sum(bit => At(plot, $"V({bus}[{bit}])", time) > 2.5 ? 1 << bit : 0);

    private void Loads(string bus, int width)
    {
        foreach (var bit in Enumerable.Range(0, width))
        {
            Part("resistor", $"R{bus}{bit}", [$"{bus}[{bit}]", "0"], ("value", "1k"));
        }
    }

    [Fact]
    public async Task A_counter_runs_as_wide_as_its_part_says()
    {
        Write("counter.v", Counter);
        Write("inverter.sv", "module inverter(input logic a, output logic q); assign q = ~a; endmodule");
        Write("parts/step.vh", "`define STEP_OF(s) (s)\n");
        Clock();
        Part("voltage", "V2", ["reset", "0"], ("value", "PULSE(0 5 5.25u 1n 1n 500n)"));
        Part("code:counter.v", "A1", ["clk", "", "a[1:0]", "n"]);
        Part("code:counter.v", "A2", ["clk", "reset", "b[3:0]", "", "x"], ("WIDTH", "4"), ("STEP", "3"));
        Loads("a", 2);
        Loads("b", 4);
        Part("resistor", "R1", ["n", "x"], ("value", "1k"));

        var plot = Results(await RunAsync());

        // The clock rises at 0.5 us, 1.5 us and so on. Both start at 1, and A2 is reset at 5.25 us for half a microsecond.
        Assert.Equal([1, 2, 3, 0, 1], new[] { 0.4e-6, 1e-6, 2e-6, 3e-6, 4e-6 }.Select(t => Number(plot, "a", 2, t)));
        Assert.Equal([1, 4, 7, 0, 0, 3], new[] { 0.4e-6, 1e-6, 2e-6, 5.3e-6, 6e-6, 7e-6 }.Select(t => Number(plot, "b", 4, t)));
        Assert.Equal((5, 0), (At(plot, "V(n)", 1.25e-6), At(plot, "V(n)", 1.75e-6)));
        Assert.Equal((5, 5, 0), (At(plot, "V(x)", 1e-6), At(plot, "V(x)", 2e-6), At(plot, "V(x)", 5.3e-6)));
    }

    /// <summary>A block and a comparator in a loop, where ngspice takes steps back that the block has already run.</summary>
    [Fact]
    public async Task A_step_that_is_taken_back_is_taken_back_in_the_module_too()
    {
        // The memory is larger than what Verilator's buffer has at once.
        Write("edges.v", """
            module edges(input sense, output drive, output [7:0] count);
              reg [63:0] memory [0:40000];
              reg [7:0] n = 0;
              always @(posedge sense) begin n <= n + 1; memory[40000][7:0] <= n + 1; end
              assign drive = !sense;
              assign count = memory[40000][7:0];
            endmodule
            """);
        Part("code:edges.v", "A1", ["sense", "drive", "c[7:0]"]);
        Part("resistor", "R1", ["drive", "x"], ("value", "1k"));
        Part("capacitor", "C1", ["x", "0"], ("value", "1n"));
        Part("schmitt", "A2", ["x", "sense"]);
        Loads("c", 5);
        Part("resistor", "R9", ["sense", "0"], ("value", "1k"));

        var plot = Results(await RunAsync(10e-6));

        var edges = Edges(plot, "V(sense)");
        Assert.InRange(edges, 5, 30);
        Assert.Equal(edges, Number(plot, "c", 5, 10e-6));
    }

    [Theory]
    [InlineData("$fatal(1, \"too warm\");", "stopped in bad.v, line 5, by $stop, $fatal or an assertion")]
    [InlineData("$stop;", "stopped in bad.v, line 5, by $stop, $fatal or an assertion")]
    public async Task A_module_that_stops_ends_the_run_with_a_message(string statement, string message)
    {
        Write("bad.v", $"module bad(input clk, output out);\n  assign out = clk;\n  always @(posedge clk)\n    if ($time > 2000)\n      {statement}\nendmodule");
        Clock();
        var part = Part("code:bad.v", "A1", ["clk", "out"]);

        var result = await RunAsync();

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        Assert.Equal($"The code block A1 (bad.v) {message}, so the run ended.", result.Outcome.Message);
        Assert.Equal([part.Id], Assert.Single(result.Diagnostics, d => d.Code == NgspiceCodes.CodeBlockFailed).Objects);
    }

    [Fact]
    public async Task After_finish_the_outputs_stay()
    {
        Write("once.v", "module once(input clk, output reg [2:0] n); always @(posedge clk) begin n <= n + 1; if (n == 2) $finish; end endmodule");
        Clock();
        Part("code:once.v", "A1", ["clk", "n[2:0]"]);
        Loads("n", 3);

        Assert.Equal(3, Number(Results(await RunAsync()), "n", 3, 9e-6));
    }

    [Theory]
    [InlineData("module wrong(input clk, output q);\n  assign q = clk +;\nendmodule", "wrong.v:2: ", "syntax error")]
    [InlineData("module wrong(input clk, output q);\n  assign q = clk;\n  missing m(clk);\nendmodule", "wrong.v:3: ", "missing")]
    [InlineData("module wrong(output reg q);\n  always\n    #5 q = ~q;\nendmodule", "wrong.v:3: ", "can wait for a time")]
    [InlineData("module wrong(input clk, output reg q);\n  always @(posedge clk) begin\n    @(negedge clk); q = 1; end\nendmodule", "wrong.v:3: ", "can wait for a time")]
    public async Task A_mistake_has_its_file_and_line(string text, string place, string message)
    {
        Write("wrong.v", text);
        Clock();
        var part = Part("code:wrong.v", "A1", ["clk"]);

        var result = await RunAsync();

        var problem = result.Diagnostics.First(d => d.Code == Application.Models.CodeBlocks.NotBuiltCode);
        Assert.StartsWith(place, problem.Message, StringComparison.Ordinal);
        Assert.Contains(message, problem.Message, StringComparison.Ordinal);
        Assert.Equal([part.Id], problem.Objects);
    }

    [Fact]
    public async Task A_parameter_that_only_the_simulator_knows_says_why_it_cannot_be()
    {
        Write("plain.v", "module plain #(parameter W = 1) (input clk, output [W-1:0] q); assign q = clk; endmodule");
        Clock();
        Part("code:plain.v", "A1", ["clk", "q[0]"], ("W", "{k}"));
        Objects.Add(new Directive(Melange.Core.ObjectId.NewId(), new(0, 500), ".param k=1"));

        var result = await RunAsync();

        Assert.Equal(RunStatus.Failed, result.Outcome.Status);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("W has to be a number", StringComparison.Ordinal));
    }
}
