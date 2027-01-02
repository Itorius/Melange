using Melange.Core;
using Melange.Library.CodeBlocks;

namespace Melange.Library.Tests;

public sealed class VerilogBlockTests
{
    private static CodeBlock? Read(string text, params CodeFile[] others) => CodeBlock.Read(new("block.v", text), others);

    private static string Pins(CodeBlock block) => string.Join(' ', block.Pins.Select(p => $"{(p.IsOutput ? '>' : '<')}{p.Name}{(p.Width is { } width ? $":{width}" : "")}"));

    private static string Parameters(CodeBlock block) => string.Join(' ', block.Parameters.Select(p => $"{p.Name}={p.Default}"));

    [Fact]
    public void The_header_of_the_module_has_its_pins_and_parameters()
    {
        var block = Read("""
            `timescale 1ns / 1ps
            `default_nettype none
            /* module old(input a); */

            // Reads the converter.
            // And more about it.
            (* keep = "yes, (a)" *)
            module reader #(
                parameter integer WIDTH = 8,   // Bits of the number
                parameter DEPTH = 1 << WIDTH, CODE = 8'h1F, // Places
                parameter real GAIN = 1.5e-3,
                parameter NAME = "a, b",
                localparam TOP = WIDTH - 1
            ) (
                input  wire                     clk, reset,   // two at once
                input  wire signed [TOP:0]      data,
                output reg  [$clog2(DEPTH)-1:0] address,
                output logic                    ready, done,
                output [0:3]                    backwards,
                input  integer                  number,
                output [1:0][7:0]               packed_
            );
              parameter NOT_SETTABLE = 3;
              always @(*) ready = reset;
              function [3:0] f(input [3:0] inside); f = inside; endfunction
            endmodule
            """)!;

        Assert.Empty(block.Problems);
        Assert.Equal(("reader", "Reads the converter"), (block.Type, block.Description));
        Assert.Equal("<clk <reset <data:8 >address:8 >ready >done >backwards:4 <number:32 >packed_:16", Pins(block));
        Assert.Equal("WIDTH=8 DEPTH= CODE=31 GAIN=1.5m", Parameters(block));
        Assert.Equal(["Bits of the number", "Places", "Places", ""], block.Parameters.Select(p => p.Description));
        Assert.Equal(["data[TOP:0]", "address[$clog2(DEPTH)-1:0]"], block.Pins.Where(p => p.Range is not null).Select(p => p.Name + p.Range));
    }

    [Fact]
    public void Ports_can_be_declared_in_the_body()
    {
        var block = Read("""
            module counter(clk, q, done);
              parameter N = 4;
              localparam M = N + 1;
              input clk;
              output [M-1:0] q;
              reg [M-1:0] q;
              output done;
              task t; input other; begin end endtask
            endmodule
            """)!;

        Assert.Empty(block.Problems);
        Assert.Equal("<clk >q:5 >done", Pins(block));
        Assert.Equal("N=4", Parameters(block));
    }

    [Fact]
    public void The_values_of_a_part_are_built_in_and_say_how_wide_its_pins_are()
    {
        var block = Read("module m #(parameter W = 4, parameter real G = 1, parameter integer N = 2, parameter BIG = 1, parameter D = W * 2) (input [W-1:0] a, output [D-1:0] q); endmodule")!;
        Assert.Empty(block.Settings);

        var wide = block.With(new Dictionary<string, string> { ["w"] = "6", ["G"] = "2", ["N"] = "2", ["BIG"] = "-5G", ["D"] = " " });

        Assert.Empty(wide.Problems);
        Assert.Equal("<a:6 >q:12", Pins(wide));
        Assert.Equal(["W=6", "G=2.0", "BIG=-64'sd5000000000"], wide.Settings);
        Assert.Equal(Parameters(block), Parameters(wide));
        Assert.Equal("<a:4 >q:1", Pins(block.With(new Dictionary<string, string> { ["D"] = "1" })));
    }

    [Theory]
    [InlineData("W", "{width}", "W has to be a number")]
    [InlineData("N", "2.5", "N has to be a whole number")]
    [InlineData("W", "65", "a has 65 bits")]
    [InlineData("W", "2.5", "can't be worked out")]
    public void A_value_that_cannot_be_built_says_so(string name, string value, string message)
    {
        var block = Read("module m #(parameter W = 4, parameter integer N = 2) (input [W-1:0] a); endmodule")!;

        var problem = Assert.Single(block.With(new Dictionary<string, string> { [name] = value }).Problems);

        Assert.Contains(message, problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("module m(\n  input a,\n  inout b);", 3, "b is an inout")]
    [InlineData("module m(input a,\n  output [WIDTH-1:0] b);", 2, "can't be worked out")]
    [InlineData("module m(input a,\n  output [clog2(5):0] b);", 2, "can't be worked out")]
    [InlineData("module m(input a,\n  output [64:0] b);", 2, "b has 65 bits")]
    [InlineData("module m(input a,\n  output b [3:0]);", 2, "b is an array")]
    [InlineData("module m(input a,\n  output real b);", 2, "b is a real number")]
    [InlineData("module m(input a,\n  state_t b);", 2, "can't be read as a pin")]
    [InlineData("module m(input a,\n\n  output A);", 3, "Two pins")]
    [InlineData("module m(input logic_a);", 1, "taken by Melange")]
    [InlineData("module m(a,\n b);\n input a;", 2, "\"b\" has no direction")]
    [InlineData("\nmodule m;", 2, "m has no pins")]
    [InlineData("\nmodule m();", 2, "m has no pins")]
    public void What_cannot_be_a_pin_has_its_line(string header, int line, string message)
    {
        var problem = Assert.Single(Read($"{header}\nendmodule")!.Problems);

        Assert.Equal(line, problem.Line);
        Assert.Contains(message, problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("7", "7")]
    [InlineData("1 + 2 * 3 ** 2", "19")]
    [InlineData("(7 - 2) / 2 % 2", "0")]
    [InlineData("5.0 / 2", "2.5")]
    [InlineData("-3 + 8'hF_F", "252")]
    [InlineData("4'b1010 | 'd5", "15")]
    [InlineData("1 << 3 >> 1", "4")]
    [InlineData("3 > 2 ? 1 == 2 ? 10 : 20 : 30", "20")]
    [InlineData("!0 && ~0 == -1", "1")]
    [InlineData("$clog2(1) + $clog2(8) + $clog2(9)", "7")]
    [InlineData("8'bx", null)]
    [InlineData("1 / 0", null)]
    [InlineData("(1", null)]
    [InlineData("1 2", null)]
    [InlineData("A", null)]
    public void Constants_are_worked_out(string expression, string? value) =>
        Assert.Equal(value, Assert.Single(Read($"module m #(parameter P = {expression})(input a); endmodule")!.Parameters).Default);

    [Fact]
    public void A_parameter_that_is_defined_by_itself_has_no_value() =>
        Assert.Contains("can't be worked out", Assert.Single(Read("module m #(parameter A = B, parameter B = A) (input [A:0] x); endmodule")!.Problems).Message, StringComparison.Ordinal);

    [Fact]
    public void Macros_and_conditions_are_followed()
    {
        var block = Read("""
            `include "config.vh"
            `define LONG \
                5
            module m(
            `ifdef WIDE
              input [`WIDTH-1:0] a,
            `else
              input a,
            `endif
            `ifndef WIDE
              input b,
            `elsif OTHER
              input c,
            `else
              input d,
            `endif
              output [`LONG:0] q);
            endmodule
            """, new CodeFile("config.vh", "`define WIDTH (`HALF * 2)\n`define HALF 6\n`define WIDE\n"))!;

        Assert.Empty(block.Problems);
        Assert.Equal("<a:12 <d >q:6", Pins(block));
        Assert.Equal(["block.v", "config.vh"], block.Files.Select(f => f.Name));
        Assert.Equal(["block.v"], block.VerilogSources);
    }

    [Fact]
    public void Files_with_modules_and_packages_that_it_uses_go_along_in_their_order()
    {
        var block = Read("module block import sizes::*; (input [sizes::W-1:0] a, output [HALF-1:0] q); parts p(a, q); // unused\nendmodule",
            new("unused.v", "module unused; endmodule"),
            new("parts.v", "`include \"sub/common.v\"\nmodule parts(input [3:0] a, output [1:0] q); leaf l(); endmodule"),
            new("sizes.sv", "package sizes; localparam W = 4; parameter HALF = W / 2; endpackage"),
            new("sub/common.v", "wire common;"),
            new("leaf.v", "module leaf; endmodule"),
            new("part.cpp", "parts"))!;

        Assert.Empty(block.Problems);
        Assert.Equal("<a:4 >q:2", Pins(block));
        Assert.Equal(["sizes.sv", "leaf.v", "parts.v", "block.v"], block.VerilogSources);
        Assert.Equal(["block.v", "leaf.v", "parts.v", "sizes.sv", "sub/common.v"], block.Files.Select(f => f.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("module sub(input a); endmodule module top(input b); sub s(b); endmodule", "top")]
    [InlineData("module top(input b); sub s(b); endmodule module sub(input a); endmodule", "top")]
    [InlineData("module block(input b); endmodule module tb; block b(); endmodule", "block")]
    public void Of_several_modules_the_one_that_no_other_uses_is_the_block(string text, string module) => Assert.Equal(module, Read(text)!.Type);

    [Theory]
    [InlineData("")]
    [InlineData("// module m(input a); endmodule")]
    [InlineData("package p; endpackage")]
    public void Other_files_are_no_blocks(string text) => Assert.Null(Read(text));

    [Fact]
    public void The_template_is_a_block()
    {
        var block = Read(CodeBlock.VerilogTemplate("Counter"))!;

        Assert.Empty(block.Problems);
        Assert.Equal(("Counter", "Counts the clock up to a limit, and starts again"), (block.Type, block.Description));
        Assert.Equal("<clk <reset >count:4 >full", Pins(block));
        Assert.Equal("WIDTH=4 LIMIT=10", Parameters(block));
    }
}
