using Melange.Analysis;
using Melange.Application.Export;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.IO;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulators.LTspice;

namespace Melange.Application.Tests;

/// <summary>All model files here are written for these tests; none is a manufacturer's.</summary>
public sealed class ImportedModelsTests : IDisposable
{
    private const string OpAmp = """
        *            non-inverting input
        *            |  inverting input
        *            |  |  positive supply
        *            |  |  |  negative supply
        *            |  |  |  |  output
        *            |  |  |  |  |
        .SUBCKT AMP  1  2  99 50 28 PARAMS: GAIN=100k
        X1 1 2 28 STAGE
        D1 28 99 DX
        .ENDS
        .SUBCKT STAGE a b c
        E1 c 0 a b 100k
        .ENDS
        .MODEL DX D(IS=1f)
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("melange-models-").FullName;
    private readonly List<string> _paths = [];
    private ImportedModels _models = new([]);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Vendor(string name, string text, string folder = "vendor")
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName, name);
        File.WriteAllText(path, text);
        return path;
    }

    private ModelFileCheck Import(string name, string text)
    {
        var path = Vendor(name, text);
        Use([.. _paths, path]);
        return ImportedModels.Check(path);
    }

    private void Use(params string[] paths)
    {
        _paths.Clear();
        _paths.AddRange(paths);
        _models = new ImportedModels(paths);
    }

    private async Task<List<PartInfo>> Scan()
    {
        var parts = new List<PartInfo>();
        await foreach (var batch in _models.ScanAsync(TestContext.Current.CancellationToken))
        {
            parts.AddRange(batch);
        }

        return parts;
    }

    [Fact]
    public async Task A_file_becomes_parts()
    {
        Assert.Empty(await Scan());

        var import = Import("amp.lib", OpAmp);

        Assert.Empty(import.Problems);
        Assert.Equal("amp.lib/AMP", import.Parts[0].Name);
        Assert.Equal(
            [("amp.lib/AMP", PartCategories.Imported), ("amp.lib/STAGE", ImportedModels.BuildingBlocks), ("amp.lib/DX", ImportedModels.BuildingBlocks)],
            (await Scan()).Select(p => (p.Name, p.Category)));
        Assert.Equal(["amp.lib/AMP", "amp.lib/STAGE", "amp.lib/DX"], _models.PartsOf(_paths[0]).Select(p => p.Name));
        Assert.Equal([new ModelLibraryReport(_paths[0], 1, 3, true)], _models.Reports);

        // The nodes keep the file's order, wherever the symbol has their pins.
        var amp = _models.LoadDefinition("amp.lib/AMP")!;
        Assert.Equal("Op amp or comparator", amp.Description);
        Assert.Equal(["IN+", "IN-", "V+", "V-", "OUT"], amp.Pins.Select(p => p.Name));
        Assert.Equal("100k", Assert.Single(amp.Parameters).Inherited);
    }

    [Theory]
    [InlineData("* 1 = Drain\n* 2 = Gate\n* 3 = Source\n.SUBCKT P 1 2 3\nM1 1 2 3 3 MM\n.MODEL MM NMOS\n.ENDS", "N-channel MOSFET", "D G S")]
    [InlineData(".SUBCKT P G D S\nM1 D G S S MM\n.MODEL MM PMOS\n.ENDS", "P-channel MOSFET", "G D S")]
    [InlineData(".SUBCKT P G D S\nR1 G D 1k\n.ENDS", "Subcircuit with 3 pins", "G D S")]
    [InlineData(".SUBCKT P 1 2 3\nQ1 1 2 3 QQ\n.MODEL QQ NPN\n.ENDS", "Subcircuit with 3 pins", "1 2 3")]
    [InlineData(".SUBCKT P Anode Cathode\nR1 Anode Cathode 1k\n.ENDS", "Diode", "A K")]
    [InlineData(".MODEL P NPN(BF=100)", "NPN transistor", "C B E")]
    [InlineData(".MODEL P PJF", "P-channel JFET", "D G S")]
    public void The_symbol_fits_what_is_known(string text, string kind, string pins)
    {
        Import("p.lib", text);

        var part = _models.LoadDefinition("p.lib/P")!;
        Assert.Equal(kind, part.Description);
        Assert.Equal(pins.Split(' '), part.Pins.Select(p => p.Name));

        // Every pin of the part is one of the symbol, at its place, on the grid.
        var symbol = _models.LoadSymbol("p.lib/P")!;
        Assert.Equal(part.Pins.Select(p => (p.Name, p.Position)), symbol.Pins.Select(p => (p.Name, p.Position)));
        Assert.All(part.Pins, p => Assert.True(p.Position.X % 16 == 0 && p.Position.Y % 16 == 0));
        Assert.Equal(part.Pins.Length, part.Pins.Select(p => p.Position).Distinct().Count());
    }

    [Fact]
    public void Included_files_are_read_too()
    {
        Vendor("blocks.inc", ".SUBCKT CORE a b\nR1 a b 7k\n.ENDS", Path.Combine("vendor", "inc"));
        var import = Import("main.lib", ".include inc\\blocks.inc\n.SUBCKT PART a b\nX1 a b CORE\n.ENDS");

        Assert.Empty(import.Problems);
        Assert.Contains("R1 a b 7k", _models.LoadDefinition("main.lib/PART")!.ModelText!(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".include blocks.inc\n.SUBCKT PART a b\nX1 a b CORE\n.ENDS", true, "It includes blocks.inc, which is not next to it. Put that file there.")]
    [InlineData(".include //server/blocks.inc\n.SUBCKT PART a b\nR1 a b 1\n.ENDS", true, "It includes //server/blocks.inc, which is not next to it. Put that file there.")]
    [InlineData(".SUBCKT PART a b\nX1 a b CORE\n.ENDS", true, "Parts of it need CORE, which it does not have. They will not simulate without it.")]
    [InlineData(".SUBCKT PART a b\nR1 a b 1\n.ENDS\n.SUBCKT CUT a b\nR1 a b 1", true, "CUT was left out: its .ends is missing.")]
    [InlineData("* LTspice Encrypted File\n* Begin:\n 50 3C", false, "It is encrypted, and its header does not say which parts and pins it has. LTspice can still use it with a symbol of its own.")]
    [InlineData("nothing of interest", false, "It has no subcircuits, and no diode or transistor models.")]
    public void Problems_are_said(string text, bool hasParts, string problem)
    {
        var check = ImportedModels.Check(Vendor("part.lib", text));

        Assert.Equal(hasParts, check.Parts.Count > 0);
        Assert.Equal([problem], check.Problems);
    }

    [Fact]
    public void An_encrypted_file_is_loaded_whole()
    {
        // As Toshiba's: the header has the .subckt line in a comment.
        const string text = """
            * LTspice Encrypted File
            *
            * Part Number     : FET1
            * Pin Assign      : 1=Drain 2=Gate 3=Source
            *.SUBCKT FET1 1 2 3
            * Begin:
              67 27 0E 6E
            """;
        var import = Import("fet_enc.lib", text);

        Assert.Empty(import.Problems);
        Assert.Equal(["D", "G", "S"], _models.LoadDefinition("fet_enc.lib/FET1")!.Pins.Select(p => p.Name));
        var parts = new[] { Part("models:fet_enc.lib/FET1", "U1", 0), Part("models:fet_enc.lib/FET1", "U2", 400) };
        var netlist = Netlist(parts);
        Assert.Single(netlist.Split('\n'), l => l.TrimEnd() == $".lib \"{_paths[0]}\"");
        Assert.Matches(@"(?m)^XU1 \S+ \S+ \S+ FET1\s*$", netlist);

        // An exported schematic brings the file along.
        var files = LTspiceExport.Create(new Project("x") { Schematic = Schematic(parts) }, Catalog(), new LTspiceDialect(), "x").Files.ToDictionary(f => f.Name, f => f.Text);
        Assert.Equal(text, files["fet_enc.lib"]);
        Assert.Contains("!.lib fet_enc.lib", files["x.asc"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_is_read_with_the_folders_in_it()
    {
        Vendor("top.lib", ".MODEL TOP D", "library");
        Vendor("a.lib", ".MODEL ONE D", "library/diodes");
        Vendor("a.lib", ".MODEL TWO D\n.MODEL THREE D", "library/fast");
        Vendor("readme.md", ".MODEL NOT D", "library");
        Vendor("notes.txt", "nothing", "library");
        var gone = Path.Combine(_root, "gone");
        Use(Path.Combine(_root, "library"), gone);

        Assert.Equal(
            [("diodes/a.lib/ONE", "Imported models/diodes"), ("fast/a.lib/TWO", "Imported models/fast"), ("fast/a.lib/THREE", "Imported models/fast"), ("top.lib/TOP", "Imported models/library")],
            (await Scan()).Select(p => (p.Name, p.Category)));
        Assert.Equal([new(Path.Combine(_root, "library"), 3, 4, true), new(gone, 0, 0, false)], _models.Reports);
        Assert.Equal("diodes/a.lib/ONE", _models.LoadDefinition("diodes/a.lib/ONE")!.Name);

        // A schematic from a computer that has the files in other folders, or only the file.
        Assert.Equal("fast/a.lib/TWO", _models.LoadDefinition("a.lib/TWO")!.Name);
        Assert.Equal("diodes/a.lib/ONE", _models.LoadDefinition("Models/old/a.lib/ONE")!.Name);
        Assert.Null(_models.LoadDefinition("a.lib/FOUR"));
    }

    [Fact]
    public async Task Of_two_files_with_the_same_name_the_first_counts()
    {
        var (first, second) = (Vendor("a.lib", ".MODEL ONE D"), Vendor("a.lib", ".MODEL TWO D", "other"));
        Use(first, second);

        Assert.Equal(["a.lib/ONE"], (await Scan()).Select(p => p.Name));
        Assert.Empty(_models.PartsOf(second));
    }

    [Fact]
    public async Task A_stopped_scan_lists_nothing()
    {
        Import("a.lib", ".MODEL ONE D");
        _models.Stop();

        Assert.Empty(await Scan());
        Assert.Empty(_models.Reports);
    }

    [Theory]
    [InlineData("../secret.lib")]
    [InlineData("..\\secret.lib")]
    [InlineData("..")]
    public void Names_do_not_lead_out_of_the_listed_folders(string name)
    {
        Vendor("a.lib", ".MODEL ONE D");
        Vendor("secret.lib", ".MODEL ONE D", ".");
        Use(Path.Combine(_root, "vendor"));

        Assert.Null(_models.LoadDefinition(name + "/ONE"));
    }

    [Fact]
    public void A_name_with_a_slash_keeps_it_in_the_netlist()
    {
        Import("a.lib", ".SUBCKT LM1/NS a b\nR1 a b 1\n.ENDS");

        Assert.Contains("LM1/NS", _models.LoadDefinition("a.lib/LM1-NS")!.Template.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Building_blocks_of_two_files_stay_apart()
    {
        // LTspice stops at a subcircuit that is defined twice, so each part keeps its own STAGE and DX inside.
        Import("one.lib", OpAmp.Replace("AMP ", "ONE ", StringComparison.Ordinal));
        Import("two.lib", OpAmp.Replace("AMP ", "TWO ", StringComparison.Ordinal).Replace("1f", "2f", StringComparison.Ordinal));

        var netlist = Netlist(Part("models:one.lib/ONE", "U1", 0), Part("models:one.lib/ONE", "U2", 400), Part("models:two.lib/TWO", "U3", 800));

        Assert.Equal(["ONE", "ONE/STAGE", "TWO", "TWO/STAGE"], Subcircuits(netlist).Order(StringComparer.Ordinal));
        Assert.Equal(["ONE/DX", "TWO/DX"], ModelsOf(netlist).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_part_keeps_its_own_definition_and_its_building_blocks_the_files()
    {
        Import("a.lib", """
            .MODEL DX D(IS=1f)
            .SUBCKT PART a b
            X1 a b CORE
            D1 a b DX
            .MODEL DX D(IS=2f)
            .ENDS
            .SUBCKT CORE a b
            D1 a b DX
            .ENDS
            """);

        var text = _models.LoadDefinition("a.lib/PART")!.ModelText!();

        Assert.Equal(["PART/DX", "PART/CORE/DX"], ModelsOf(text));
        Assert.Equal(["2f", "1f"], text.Split('\n').Where(l => l.StartsWith(".MODEL", StringComparison.Ordinal)).Select(l => l.Split('=')[1].TrimEnd(')')));
    }

    [Fact]
    public void Imported_models_do_not_load_the_standard_ones()
    {
        // LTspice stops at a model that is in the netlist and in standard.dio too.
        Import("d.lib", ".MODEL 1N4148 D(IS=2.5n)");

        var netlist = Netlist(Part("models:d.lib/1N4148", "D1", 0));

        Assert.Contains(".MODEL 1N4148 D(IS=2.5n)", netlist, StringComparison.Ordinal);
        Assert.DoesNotContain("standard.dio", netlist, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^D1 \S+ \S+ 1N4148\s*$", netlist);
    }

    [Fact]
    public void An_exported_schematic_brings_the_models_in_a_file()
    {
        Import("amp.lib", OpAmp);
        var project = new Project("my amp") { Schematic = Schematic(Part("models:amp.lib/AMP", "U1", 0), Part("models:amp.lib/AMP", "U2", 400)) };

        var files = LTspiceExport.Create(project, Catalog(), new LTspiceDialect(), "my amp").Files.ToDictionary(f => f.Name, f => f.Text);

        Assert.Equal(["AMP", "AMP/STAGE"], Subcircuits(files["my amp-models.lib"]));
        Assert.Contains("!.lib \"my amp-models.lib\"", files["my amp.asc"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_with_its_own_copies_is_the_same_without_the_model_files()
    {
        Import("amp.lib", OpAmp);
        Import("d.lib", ".MODEL 1N4148 D(IS=2.5n)");
        var document = Schematic(Part("models:amp.lib/AMP", "U1", 0), Part("models:amp.lib/AMP", "U2", 400), Part("models:d.lib/1N4148", "D1", 800), Part("melange-basic:resistor", "R1", 1200));
        var library = Catalog();
        var used = ProjectParts.NotKept(document, library);
        Assert.Equal(["amp.lib/AMP", "d.lib/1N4148"], used.Select(r => r.Name));
        var before = Text(document, library);

        var kept = new KeepParts([.. used.Select(r => ProjectParts.Copy(r, library)!)]).Apply(document);
        Assert.Empty(ProjectParts.NotKept(kept, library));
        var file = Path.Combine(_root, "project", "p.mproj");
        ProjectStore.Save(new Project("p") { Schematic = kept }, file);
        Assert.True(File.Exists(Path.Combine(_root, "project", "library", "parts", "amp.mpart")));
        var opened = ProjectStore.Load(file);

        Assert.Empty(opened.Diagnostics);
        Assert.Equal(kept, opened.Project!.Schematic);
        var elsewhere = LibraryCatalog.CreateBasic();
        Assert.Equal(before, Text(opened.Project.Schematic, elsewhere));
        var symbol = BlockCatalog.For(elsewhere, opened.Project.Schematic).FindSymbol("models:amp.lib/AMP")!;
        Assert.Equal(library.FindSymbol("models:amp.lib/AMP")!.Pins, symbol.Pins);
        Assert.Equal(library.FindSymbol("models:amp.lib/AMP")!.Graphics, symbol.Graphics);

        string Text(SchematicDocument schematic, LibraryCatalog catalog) =>
            new NetlistService(catalog).Netlist(schematic, new SimulationProfile("Run", new OperatingPoint()), new LTspiceDialect(), "test").Artifact.Text;
    }

    [Fact]
    public void The_projects_copy_counts_until_it_is_removed()
    {
        Import("d.lib", ".MODEL DX D(IS=1n)");
        var reference = ComponentRef.Parse("models:d.lib/DX");
        var document = Schematic(Part("models:d.lib/DX", "D1", 0));
        document = new KeepParts([ProjectParts.Copy(reference, Catalog())!]).Apply(document);
        Import("d.lib", ".MODEL DX D(IS=2n)");
        var library = Catalog();

        Assert.Contains("IS=1n", Model(document), StringComparison.Ordinal);
        Assert.Contains("IS=2n", Model(new KeepParts([ProjectParts.Copy(reference, library)!]).Apply(document)), StringComparison.Ordinal);
        Assert.Contains("IS=2n", Model(new RemovePart(reference).Apply(document)), StringComparison.Ordinal);

        string Model(SchematicDocument from) => BlockCatalog.For(library, from).Find("models:d.lib/DX")!.ModelText!();
    }

    [Fact]
    public void Two_names_for_one_part_bring_its_model_once()
    {
        // A part is also found by its file's name alone, so a schematic can have it under two names.
        Import("amp.lib", OpAmp);
        var document = Schematic(Part("models:amp.lib/AMP", "U1", 0), Part("models:old/amp.lib/AMP", "U2", 400));
        var library = Catalog();
        document = new KeepParts([.. ProjectParts.NotKept(document, library).Select(r => ProjectParts.Copy(r, library)!)]).Apply(document);
        Assert.Equal(2, document.Parts.Count);

        var netlist = new NetlistService(library).Netlist(document, new SimulationProfile("Run", new OperatingPoint()), new LTspiceDialect(), "test").Artifact.Text;

        Assert.Equal(["AMP", "AMP/STAGE"], Subcircuits(netlist));
    }

    [Fact]
    public void Only_parts_of_model_files_that_can_be_read_are_copied()
    {
        Import("fet_enc.lib", "* LTspice Encrypted File\n* .SUBCKT FET1 D G S\n* Begin:\n 50 3C");
        Assert.NotNull(Catalog().Find("models:fet_enc.lib/FET1")?.ModelPath);
        var document = Schematic(Part("models:fet_enc.lib/FET1", "U1", 0), Part("melange-basic:resistor", "R1", 400), Part("models:gone.lib/X", "U2", 800));

        Assert.Empty(ProjectParts.NotKept(document, Catalog()));
        Assert.Null(ProjectParts.Copy(ComponentRef.Parse("models:fet_enc.lib/FET1"), Catalog()));
    }

    private LibraryCatalog Catalog()
    {
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(_models);
        return catalog;
    }

    private static ComponentInstance Part(string reference, string designator, int x) => new(ObjectId.NewId(), ComponentRef.Parse(reference), designator, new GridPoint(x, 0));

    private static SchematicDocument Schematic(params ComponentInstance[] parts) => SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main").With(parts));

    private string Netlist(params ComponentInstance[] parts) =>
        new NetlistService(Catalog()).Netlist(Schematic(parts), new SimulationProfile("Run", new OperatingPoint()), new LTspiceDialect(), "test").Artifact.Text;

    /// <summary>The subcircuits of a netlist, with those they are in before them.</summary>
    private static List<string> Subcircuits(string netlist) => Scopes(netlist, ".subckt");

    private static List<string> ModelsOf(string netlist) => Scopes(netlist, ".model");

    private static List<string> Scopes(string netlist, string directive)
    {
        var found = new List<string>();
        var open = new List<string>();
        foreach (var words in netlist.Split('\n').Select(l => l.Split([' ', '(', '\r'], StringSplitOptions.RemoveEmptyEntries)).Where(w => w.Length > 0))
        {
            var isSubcircuit = words[0].Equals(".subckt", StringComparison.OrdinalIgnoreCase);
            if (words[0].Equals(directive, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(string.Join('/', open.Append(words[1])));
            }

            if (isSubcircuit)
            {
                open.Add(words[1]);
            }
            else if (words[0].Equals(".ends", StringComparison.OrdinalIgnoreCase))
            {
                open.RemoveAt(open.Count - 1);
            }
        }

        return found;
    }
}
