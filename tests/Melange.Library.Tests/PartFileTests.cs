using System.Collections.Immutable;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Library.Basic;
using Melange.Library.VerilogA;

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
        var text = PartFile.Write(Reference, Everything(), null).Replace("\"version\": 1", "\"version\": 3", StringComparison.Ordinal);

        Assert.True(PartFile.Read(text) is { IsNewerVersion: true, Part: not null });
    }

    [Fact]
    public void A_part_with_a_model_that_only_the_simulator_reads_is_not_written()
    {
        var encrypted = new ComponentDefinition("models", "a", "X", [], [], "{name} 0 A") { ModelPath = "/a.lib" };

        Assert.False(PartFile.CanWrite(encrypted));
        Assert.Throws<ArgumentException>(() => PartFile.Write("models:a", encrypted, null));
    }

    private static ComponentDefinition VerilogA(VerilogAModel? model = null) => new("models", "r.va/r", "N", [new("P", new(0, 0)), new("N", new(0, 64))], [], "{name} {nodes} r")
    {
        VerilogA = model ?? VerilogAModel.FromSource("r", [new("main/r.va", "`include \"../laws.va\"\nmodule r(p, n);\nendmodule\n"), new("laws.va", "// none\n")]) with { InstanceParameters = ["w", "m"] },
    };

    [Fact]
    public void A_Verilog_A_model_is_kept_with_its_source_and_has_to_be_agreed_to()
    {
        var text = PartFile.Write("models:r.va/r", VerilogA(), null);

        var read = PartFile.Read(text);

        Assert.Null(read.Problem);
        Assert.False(read.IsNewerVersion);
        var (model, original) = (read.Part!.Definition.VerilogA!, VerilogA().VerilogA!);
        Assert.Contains("\"version\": 2", text, StringComparison.Ordinal);
        Assert.Contains("\"version\": 1", PartFile.Write(Reference, Everything(), null), StringComparison.Ordinal);
        Assert.Equal(original.Files, model.Files);
        Assert.Equal(original.Hash, model.Hash);
        Assert.Contains("W", model.InstanceParameters);
        Assert.True(model.IsFromProject);
        Assert.False(original.IsFromProject);
        Assert.Equal(text, PartFile.Write("models:r.va/r", read.Part.Definition, null));
    }

    [Theory]
    [InlineData("laws.va\"", "../laws.va\"")]
    [InlineData("laws.va\"", "/etc/laws.va\"")]
    [InlineData("laws.va\"", "C:\\\\laws.va\"")]
    [InlineData("\"module\": \"r\"", "\"module\": \"r x\"")]
    public void A_Verilog_A_model_cannot_lead_out_of_its_folder_or_have_another_name(string good, string bad)
    {
        var text = PartFile.Write("models:r.va/r", VerilogA(), null);
        var at = text.LastIndexOf(good, StringComparison.Ordinal);
        Assert.True(at > 0);

        var read = PartFile.Read(string.Concat(text.AsSpan(0, at), bad, text.AsSpan(at + good.Length)));

        Assert.Null(read.Part);
        Assert.NotNull(read.Problem);
    }

    [Fact]
    public void A_compiled_model_is_not_kept_in_a_project() =>
        Assert.False(PartFile.CanWrite(VerilogA(VerilogAModel.FromCompiled("r", "/r.osdi", "00"))));
}
