using Melange.Formats.LTspice.Models;

namespace Melange.Simulators.LTspice.Tests;

/// <summary>All files here are written for these tests; none is a manufacturer's.</summary>
public sealed class ModelLibraryReaderTests
{
    private static ModelLibrary Read(string text) => ModelLibraryReader.Read(text, "test.lib");

    [Fact]
    public void A_subcircuit_has_its_nodes_and_parameters()
    {
        var library = Read("""
            * A part
            .SUBCKT AMP in out ; a comment
            + vcc vee PARAMS: gain = 1k
            + off={2 * 3}
            E1 out 0 in 0 {gain}
            .ENDS AMP
            """);

        var part = Assert.Single(library.Subcircuits);
        Assert.Equal("AMP", part.Name);
        Assert.Equal(["in", "out", "vcc", "vee"], part.Nodes);
        Assert.Equal([new("gain", "1k"), new("off", "{2 * 3}")], part.Parameters);
        Assert.Null(part.Unsupported);
        Assert.StartsWith("* A part\n.SUBCKT AMP", part.Text, StringComparison.Ordinal);
        Assert.EndsWith(".ENDS AMP", part.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Comments_name_the_nodes()
    {
        // The ladder that many op amp models have.
        AssertLabels(["non-inverting input", "inverting input", "positive supply", "negative supply", "output"], """
            * connections:   non-inverting input
            *                |  inverting input
            *                |  |  positive supply
            *                |  |  |  negative supply
            *                |  |  |  |  output
            *                |  |  |  |  |
            .subckt OPA      1  2  99 50 28
            R1 1 2 1k
            .ends
            """);

        // A row over the nodes, a list, and a list after the line.
        AssertLabels(["D", "G", "S"], "*             D  G  S\n.SUBCKT FET 10 20 30\nR1 10 20 1\n.ENDS");
        AssertLabels(["Drain", "Gate", "Source"], ".SUBCKT FET 1 2 3\n* 1 = Drain\n* 2 = Gate\n* 3 = Source\nR1 1 2 1\n.ENDS");

        static void AssertLabels(string[] expected, string text) => Assert.Equal(expected, Assert.Single(Read(text).Subcircuits).NodeLabels!);
    }

    [Fact]
    public void Comments_that_say_something_else_name_nothing()
    {
        Assert.Null(Assert.Single(Read("* Copyright 2020, all rights reserved\n* Rev 1 of 2 3\n.SUBCKT FET 10 20 30\nR1 10 20 1\n.ENDS").Subcircuits).NodeLabels);
    }

    [Theory]
    [InlineData(".SUBCKT GATE A B Y\nU1 NAND(2) DPWR DGND A B Y D_G IO_STD\n.ENDS", ModelLibraryReader.DigitalReason)]
    [InlineData(".SUBCKT GATE A Y OPTIONAL: DPWR=$G_DPWR DGND=$G_DGND\n.ENDS", ModelLibraryReader.DigitalReason)]
    [InlineData(".SUBCKT PART 1 2 {A=1 B=2}\nR1 1 2 1k\n.ENDS", ModelLibraryReader.OtherSimulatorReason)]
    [InlineData(".SUBCKT PART 1 2\n$CDNENCSTART\n0a1b2c\n$CDNENCFINISH\n.ENDS", ModelLibraryReader.EncryptedReason)]
    [InlineData(".SUBCKT PART 1 2\nR1 1 2 1k\n", ModelLibraryReader.UnclosedReason)]
    [InlineData(".LIB TYPICAL\n.SUBCKT PART 1 2\nR1 1 2 1k\n.ENDS\n.ENDL TYPICAL", ModelLibraryReader.SectionReason)]
    public void What_LTspice_cannot_run_is_known(string text, string reason) =>
        Assert.Equal(reason, Assert.Single(Read(text).Subcircuits).Unsupported);

    [Fact]
    public void An_encrypted_file_has_nothing_to_read()
    {
        var library = Read("* LTspice Encrypted File\n*\n* This encrypted file has been supplied by a 3rd party\n* Begin:\n  50 3C 3A\n");

        Assert.True(library.IsEncrypted);
        Assert.Empty(library.Subcircuits);
    }

    [Fact]
    public void Inner_definitions_belong_to_their_subcircuit()
    {
        var library = Read("""
            .param VT=26m
            .model DX D(IS=1f)
            .subckt OUTER a b k=1
            X1 a b INNER
            .model DX D(IS=2f)
            .param own=2
            .subckt INNER p q
            .model DEEP D
            D1 p q DEEP
            .ends INNER
            .ends OUTER
            .include other.lib
            .lib "with space.lib"
            """);

        var outer = Assert.Single(library.Subcircuits);
        Assert.Equal(["DX", "own", "INNER", "k"], outer.Inner);
        Assert.Equal(["INNER"], outer.Uses);
        Assert.Equal(["DX"], library.Models.Select(m => m.Name));
        Assert.Equal([["VT"], ["DX"]], library.Shared.Select(s => s.Names));
        Assert.Equal(["other.lib", "with space.lib"], library.Includes);
        Assert.Contains("INNER", library.Defined);
    }

    [Fact]
    public void The_type_of_a_model_is_the_whole_word()
    {
        // d_and and d_dt are digital and analog code models, not diodes.
        var library = Read(".model A d_and(rise_delay=1n)\n.model B D(IS=1f)\n.model C VDMOS(pchan Vto=-2)");

        Assert.Equal(["D_AND", "D", "PMOS"], library.Models.Select(m => m.DeviceType));
    }

    [Fact]
    public void The_first_transistor_tells_the_polarity()
    {
        var library = Read(".model GP PMOS\n.subckt A D G S\nM1 D G S S GP\n.ends\n.subckt B C B E\nQ1 C B E QN 2\n.model QN NPN\n.ends");

        Assert.Equal(["PMOS", "NPN"], library.Subcircuits.Select(s => s.TransistorType));
    }
}
