using System.Collections.Immutable;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Library.Basic;

namespace Melange.Library.Tests;

public class PartFileTests
{
    private const string Reference = "models:vendor/a.lib/LM1";

    private static ComponentDefinition Everything() => new(
        "models", "vendor/a.lib/LM1", "X",
        [new("IN", new GridPoint(0, 0)), new("OUT", new GridPoint(96, 0))],
        [
            new("gain", ParameterKind.Number, Unit.Ohm, Required: true, Default: "1k", Description: "Gain") { DisplayName = "Voltage gain", AllowsEquation = true },
            new("tol", ParameterKind.Text) { IsWritten = false, Inherited = "5" },
        ],
        "{name} {nodes} LM1{?gain: gain={gain}}")
    {
        Description = "Amplifier, 2 µA",
        DialectTemplates = ImmutableDictionary<string, SpiceTemplate>.Empty.Add("ngspice", SpiceTemplate.Parse("{name} {nodes} LM1")),
        ModelParameter = "gain",
        UnconnectedNode = "0",
        ModelText = () => "* \"quoted\"\n.subckt LM1 a b\n+ params: gain=1\n\nR1 a b 1\n.ends",
    };

    [Fact]
    public void Everything_round_trips()
    {
        var text = PartFile.Write(Reference, Everything(), BasicSymbols.Find("resistor"));

        var read = PartFile.Read(text);

        Assert.Null(read.Problem);
        Assert.False(read.IsNewerVersion);
        var (reference, definition, symbol) = read.Part!;
        Assert.Equal(Reference, reference);
        Assert.Equal(Reference, definition.Reference);
        Assert.Equal(Everything().Pins, definition.Pins);
        Assert.Equal(Everything().Parameters, definition.Parameters);
        Assert.Equal(Everything().ModelText!(), definition.ModelText!());
        Assert.Equal(BasicSymbols.Find("resistor")!.Graphics, symbol!.Graphics);
        Assert.Equal(text, PartFile.Write(reference, definition, symbol));
        Assert.DoesNotContain('\r', text);
    }

    [Theory]
    [InlineData("\"{name} {nodes} LM1", "\"* {name} {nodes} LM1")] // not the part's own line
    [InlineData("\"{name} {nodes} LM1", "\"{name} {nodes} LM1\\n.include /etc/passwd")]
    [InlineData("\"unconnectedNode\": \"0\"", "\"unconnectedNode\": \"0\\n.tran 1\"")]
    [InlineData("melange.part", "melange.symbol")]
    [InlineData("\"kind\": \"Text\"", "\"kind\": \"3\"")]
    [InlineData("\"prefix\": \"X\"", "\"prefix\": \"XY\"")]
    [InlineData("models:vendor", "vendor")]
    [InlineData("\"position\"", "\"at\"")]
    public void A_file_with_something_wrong_is_refused(string good, string bad)
    {
        var text = PartFile.Write(Reference, Everything(), null);
        Assert.Contains(good, text, StringComparison.Ordinal);

        var read = PartFile.Read(text.Replace(good, bad, StringComparison.Ordinal));

        Assert.Null(read.Part);
        Assert.NotNull(read.Problem);
    }

    [Fact]
    public void A_newer_file_says_so()
    {
        var text = PartFile.Write(Reference, Everything(), null).Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal);

        Assert.True(PartFile.Read(text) is { IsNewerVersion: true, Part: not null });
    }

    [Fact]
    public void A_part_with_a_model_that_only_the_simulator_reads_is_not_written()
    {
        var encrypted = new ComponentDefinition("models", "a", "X", [], [], "{name} 0 A") { ModelPath = "/a.lib" };

        Assert.False(PartFile.CanWrite(encrypted));
        Assert.Throws<ArgumentException>(() => PartFile.Write("models:a", encrypted, null));
    }
}
