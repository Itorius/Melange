using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Library;
using Melange.Library.Basic;
using Melange.Library.VerilogA;
using Melange.Schematic;
using Melange.Simulators.Ngspice;

namespace Melange.Netlist.Tests;

/// <summary>How ngspice is given the parts with a model in Verilog-A.</summary>
public class VerilogATests
{
    private static ComponentDefinition Definition(string name, string module, string source = "", VerilogAModel? model = null) => new(
        "models", name, "N",
        [new("P", new(0, 0)), new("N", new(0, 64))],
        [new("model", ParameterKind.Text), new("r"), new("tc"), new("kind", ParameterKind.Text)],
        $"{{name}} {{nodes}} {{?model:{{model}} }}{module}{{?r: r={{r}}}}{{?tc: tc={{tc}}}}{{?kind: kind={{kind}}}}")
    {
        ModelParameter = "model",
        VerilogA = (model ?? VerilogAModel.FromSource(module, [new("m.va", source)])) with { InstanceParameters = ["r"] },
    };

    private static NetlistArtifact Write(string? directive, params (ComponentDefinition Definition, (string, string)[] Values)[] parts)
    {
        var objects = new List<SheetObject>();
        for (var i = 0; i < parts.Length; i++)
        {
            var x = i * 400;
            objects.Add(new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse(parts[i].Definition.Reference), $"N{i + 1}", new(x, 0)) { Properties = PropertyBag.Create(parts[i].Values) });
            objects.Add(new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:ground"), $"G{i + 1}", new(x, 64)));
            objects.Add(new NetLabel(ObjectId.NewId(), new(x, 0), "in"));
        }

        if (directive is not null)
        {
            objects.Add(new Directive(ObjectId.NewId(), new(0, 500), directive));
        }

        var catalog = new ComponentCatalog([.. BasicLibrary.All, .. parts.Select(p => p.Definition).Distinct()]);
        var document = new Elaborator(catalog).Elaborate(SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(objects)), new SimulationProfile("Bias", new OperatingPoint()), "Test").Document;
        return new NgspiceDialect().Write(document);
    }

    private static List<string> Lines(NetlistArtifact artifact) => [.. artifact.Text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith('N') || l.StartsWith(".model", StringComparison.Ordinal))];

    [Fact]
    public void Every_part_has_a_model_of_its_own_with_the_values_that_belong_to_one()
    {
        var part = Definition("a.va/resistor", "resistor");

        var netlist = Write(null, (part, [("r", "4k7"), ("tc", "1m"), ("kind", "thin film")]), (part, []));

        Assert.Empty(netlist.Diagnostics);
        Assert.Equal(
            [
                "N1 melange_ix_N1__P melange_ix_N1__N melange_N1 r=4.7k",
                ".model melange_N1 melange_resistor tc=1m kind=\"thin film\"",
                "N2 melange_ix_N2__P melange_ix_N2__N melange_N2",
                ".model melange_N2 melange_resistor",
            ],
            Lines(netlist));
        Assert.Equal([("N1", 2), ("N2", 2)], netlist.VerilogA.Select(u => (u.Designator, u.Pins)));
    }

    [Fact]
    public void A_model_of_the_project_is_used_as_it_is()
    {
        var netlist = Write(".model thin myres tc=2m", (Definition("a.va/myres", "myres"), [("model", "thin"), ("r", "5"), ("tc", "1m")]));

        Assert.Equal(["N1 melange_ix_N1__P melange_ix_N1__N thin r=5", ".model thin myres tc=2m"], Lines(netlist));
        var problem = Assert.Single(netlist.Diagnostics);
        Assert.Equal((NgspiceCodes.ModelDiffers, DiagnosticSeverity.Warning), (problem.Code, problem.Severity));
    }

    [Fact]
    public void A_model_for_something_else_says_which_one_the_part_needs()
    {
        var netlist = Write(".model thin psp103va tc=2m", (Definition("a.va/resistor", "resistor"), [("model", "thin")]));

        var problem = Assert.Single(netlist.Diagnostics);
        Assert.Equal((NgspiceCodes.MissingModel, true), (problem.Code, problem.IsError));
        Assert.Contains("is for psp103va. A model for this part is: .model thin melange_resistor", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_sources_with_one_module_cannot_be_in_a_circuit()
    {
        var problem = Assert.Single(Write(null, (Definition("a.va/m1", "m1", "one"), []), (Definition("b.va/m1", "m1", "two"), [])).Diagnostics);

        Assert.Equal((NgspiceCodes.UnsupportedPart, true), (problem.Code, problem.IsError));
    }

    [Fact]
    public void A_compiled_module_with_a_name_of_ngspice_cannot_be_reached()
    {
        var compiled = Definition("a.osdi/diode", "diode", model: VerilogAModel.FromCompiled("diode", "/a.osdi", "00"));

        Assert.Contains(Write(null, (compiled, [])).Diagnostics, d => d.IsError && d.Code == NgspiceCodes.UnsupportedPart);
    }

    [Theory]
    [InlineData("m.control\nshell ls\n.endc")]
    [InlineData("x\nosdi a.osdi")]
    public void A_value_cannot_bring_lines_along(string value) =>
        Assert.DoesNotContain(Write(null, (Definition("a.va/myres", "myres"), [("kind", value)])).Text.Split('\n'), l => l.StartsWith("shell", StringComparison.Ordinal) || l.StartsWith("osdi", StringComparison.Ordinal) || l.StartsWith(".control", StringComparison.Ordinal));
}
