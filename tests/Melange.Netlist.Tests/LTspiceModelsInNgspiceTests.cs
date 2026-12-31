using System.Text;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Units;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Simulators.LTspice.Library;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

/// <summary>The models of an installed LTspice in a netlist for ngspice. The library is written for these tests in LTspice's formats; no vendor files.</summary>
public sealed class LTspiceModelsInNgspiceTests : IDisposable
{
    private static readonly SimulationProfile Bias = new("Bias", new OperatingPoint());

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
    private readonly LibraryCatalog _catalog = LibraryCatalog.CreateBasic();
    private readonly List<SheetObject> _objects = [];
    private LTspiceModelLibrary? _library;

    public LTspiceModelsInNgspiceTests()
    {
        File("cmp/standard.dio", "* diodes\n.model DTEST D(Is=1n Rs=.5 Cjo=2p nbvl=3 Vpk=50 mfg=Test)\n.model DPLAIN D(Is=1n)\n.model DIDEAL D(Ron=1 Roff=1Meg Vfwd=.5)\n", Encoding.Unicode);
        Symbol("Amp", "amp.lib");
        Symbol("Other", "other.lib", "Amp");
        Symbol("Same", "same.lib");
        Symbol("Gate", "gate.lib");
        Symbol("Secret", "secret.sub");
        Symbol("Gone", "gone.lib");
        Symbol("Loose", null);
        Symbol("Dot", "dot.lib", "Dot-1.5\nSYMATTR SpiceLine R=2k");
        File("sub/dot.lib", ".subckt Dot-1.5 a b\nR1 a b {R}\n.ends\n");
        File("sub/amp.lib", ".subckt Amp a b\nR1 a c 1k noiseless\nD1 c b DL\n.ends\n.model DL D(Is=1p)\n.subckt Hidden a b\nR1 a b 1\n.ends\n");
        File("sub/other.lib", ".subckt Amp a b\nD1 a b DL\n.ends\n.model DL D(Is=2p)\n");
        File("sub/same.lib", ".subckt Same a b\nD1 a b DL\n.ends\n.model DL D(Is=1p)\n");
        File("sub/gate.lib", ".subckt Gate a b\nA1 a 0 0 0 0 0 b 0 SAMPLEHOLD\n.ends\n");
        File("sub/secret.sub", "* LTspice Encrypted File\n*\n* Begin:\n  12 34 56 78\n* End 1 2\n");
        File("sub/loose.lib", ".subckt Loose a b\nR1 a b 42\n.ends\n");
        _library = new LTspiceModelLibrary(_folder);
        _catalog.Add(new LTspiceLibrarySource(_folder));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void File(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
    }

    private void Symbol(string name, string? file, string? subcircuit = null) => File($"sym/{name}.asy", $"""
        Version 4
        SymbolType CELL
        LINE Normal 0 0 0 64
        SYMATTR Prefix X
        SYMATTR Value {subcircuit ?? name}
        {(file is null ? "SYMATTR Description A part" : "SYMATTR ModelFile " + file)}
        PIN 0 0 NONE 0
        PINATTR PinName A
        PINATTR SpiceOrder 1
        PIN 0 64 NONE 0
        PINATTR PinName B
        PINATTR SpiceOrder 2

        """);

    /// <summary>A two-pin part from the net "in" to ground.</summary>
    private ComponentInstance Part(string reference, string designator, params (string, string)[] properties)
    {
        var x = _objects.Count * 100;
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse(reference), designator, new(x, 0)) { Properties = PropertyBag.Create(properties) };
        _objects.Add(part);
        _objects.Add(new NetLabel(ObjectId.NewId(), new(x, 0), "in"));
        _objects.Add(new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:ground"), $"G{_objects.Count}", new(x, 64)));
        return part;
    }

    private NetlistArtifact Write(SimulationProfile? profile = null)
    {
        Part("melange-basic:voltage", "V1", ("value", "1"));
        var document = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(_objects));
        return new NgspiceDialect(() => _library).Write(new Elaborator(_catalog).Elaborate(document, profile ?? Bias, "Test").Document);
    }

    private static Diagnostic Only(NetlistArtifact artifact) => Assert.Single(artifact.Diagnostics);

    [Fact]
    public void A_standard_model_is_written_into_the_netlist()
    {
        Part("melange-basic:diode", "D1", ("model", "dplain"));
        Part("melange-basic:diode", "D2", ("model", "DPLAIN"));

        var artifact = Write();

        Assert.Empty(artifact.Diagnostics);
        Assert.Contains("\n.options reltol=1e-5\n", artifact.Text, StringComparison.Ordinal);
        Assert.Equal(".model DPLAIN D(is=1n)", Assert.Single(artifact.Text.Split('\n'), l => l.StartsWith(".model", StringComparison.Ordinal)));
    }

    [Fact]
    public void Ratings_are_left_out_and_parameters_ngspice_does_not_know_are_a_warning()
    {
        var part = Part("melange-basic:diode", "D1", ("model", "DTEST"));

        var artifact = Write();

        Assert.Contains("\n.model DTEST D(is=1n rs=.5 cjo=2p)\n", artifact.Text, StringComparison.Ordinal);
        var warning = Only(artifact);
        Assert.Equal((NgspiceCodes.ModelDiffers, false), (warning.Code, warning.IsError));
        Assert.Contains("(nbvl)", warning.Message, StringComparison.Ordinal);
        Assert.Equal([part.Id], warning.Objects);
    }

    [Fact]
    public void A_part_with_parameters_names_the_subcircuit_without_its_dot()
    {
        Part("ltspice:Dot", "U1");

        var artifact = Write();

        var line = Assert.Single(artifact.Text.Split('\n'), l => l.StartsWith("XU1 ", StringComparison.Ordinal)).Split(' ');
        Assert.Empty(artifact.Diagnostics);
        Assert.Contains($"\n.subckt {line[^2]} a b params: R=0\n", artifact.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_part_brings_the_subcircuit_of_its_file_and_what_that_uses()
    {
        Part("ltspice:Amp", "U1");
        Part("ltspice:Amp", "U2");
        Part("ltspice:Same", "U3");

        var artifact = Write();

        Assert.Empty(artifact.Diagnostics);
        Assert.Single(artifact.Text.Split('\n'), l => l == ".subckt Amp a b");
        Assert.Single(artifact.Text.Split('\n'), l => l == ".subckt Same a b");
        Assert.Contains("\nR1 a c 1k noisy=0\n", artifact.Text, StringComparison.Ordinal);
        Assert.Equal(2, artifact.Text.Split('\n').Count(l => l == ".model DL D(is=1p)")); // inside each
        Assert.DoesNotContain("Hidden", artifact.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Secret", "encrypted")]
    [InlineData("Gate", "SAMPLEHOLD")]
    [InlineData("Gone", "does not have")]
    public void Parts_that_cannot_work_say_why(string name, string reason)
    {
        var part = Part("ltspice:" + name, "U1");

        var error = Only(Write());

        Assert.Equal((NgspiceCodes.UnsupportedPart, true), (error.Code, error.IsError));
        Assert.Contains("U1", error.Message, StringComparison.Ordinal);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        Assert.Equal([part.Id], error.Objects);
    }

    [Fact]
    public void An_idealized_diode_outside_of_a_subcircuit_is_an_error()
    {
        Part("melange-basic:diode", "D1", ("model", "DIDEAL"));

        Assert.Equal(NgspiceCodes.UnsupportedPart, Only(Write()).Code);
    }

    [Fact]
    public void Two_subcircuits_of_one_name_are_an_error()
    {
        Part("ltspice:Amp", "U1");
        var other = Part("ltspice:Other", "U2");

        var error = Only(Write());

        Assert.Contains(".subckt amp", error.Message, StringComparison.Ordinal);
        Assert.Equal([other.Id], error.Objects);
    }

    [Fact]
    public void Without_LTspice_the_messages_say_that_it_helps()
    {
        _library = null;
        Part("ltspice:Amp", "U1");
        Part("melange-basic:diode", "D1", ("model", "DPLAIN"));

        var artifact = Write();

        Assert.Equal([NgspiceCodes.MissingModel, NgspiceCodes.UnsupportedPart], artifact.Diagnostics.Select(d => d.Code).Order(StringComparer.Ordinal));
        Assert.All(artifact.Diagnostics, d => Assert.Contains("when LTspice is installed", d.Message.Replace("when it is installed", "when LTspice is installed", StringComparison.Ordinal), StringComparison.Ordinal));
    }

    [Fact]
    public void A_directive_can_load_a_file_of_the_library()
    {
        Part("ltspice:Loose", "U1");
        _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), ".lib loose.lib\n.param x=1"));

        var artifact = Write();

        Assert.Empty(artifact.Diagnostics);
        Assert.Contains("\n* .lib loose.lib\n.param x=1\n", artifact.Text, StringComparison.Ordinal);
        Assert.Contains("\nR1 a b 42\n", artifact.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_model_of_the_project_comes_first()
    {
        Part("melange-basic:diode", "D1", ("model", "DPLAIN"));
        _objects.Add(new Directive(ObjectId.NewId(), new(0, 500), ".model DPLAIN D(Is=5n)"));

        var artifact = Write();

        Assert.Empty(artifact.Diagnostics);
        Assert.Single(artifact.Text.Split('\n'), l => l.StartsWith(".model DPLAIN", StringComparison.Ordinal));
    }

    [Fact]
    public void Noise_a_model_loses_is_a_warning_in_a_noise_analysis_only()
    {
        File("sub/amp.lib", ".subckt Amp a b\nA1 a 0 0 0 0 0 b 0 OTA g=1m iout=1m vhigh=1e308 vlow=-1e308 en=5n\nR1 b 0 1k\n.ends\n");
        Part("ltspice:Amp", "U1");
        Assert.Empty(Write().Diagnostics);
        _objects.RemoveRange(_objects.Count - 3, 3);

        var artifact = Write(new SimulationProfile("Noise", new Noise("V(in)", "V1", AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e3))));

        Assert.Equal(NgspiceCodes.ModelDiffers, Only(artifact).Code);
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\secret.txt")]
    public void Files_outside_of_the_library_are_not_read(string file)
    {
        System.IO.File.WriteAllText(Path.Combine(Path.GetDirectoryName(_folder)!, "secret.txt"), ".subckt S a b\nR1 a b 1\n.ends\n");

        Assert.False(_library!.HasFile(file));
        Assert.Null(_library.Find(file, "S", isSubcircuit: true));
    }
}
