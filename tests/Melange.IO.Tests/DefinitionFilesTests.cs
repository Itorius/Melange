using System.Text.Json.Nodes;
using Melange.Analysis;
using Melange.Core;
using Melange.IO.Json;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Schematic;

namespace Melange.IO.Tests;

/// <summary>Parameters in sheet files, models in the project's models file, and projects from before both.</summary>
public sealed class DefinitionFilesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    private string ProjectFile => Path.Combine(_folder, "p.mproj");

    private string ModelsFile => Path.Combine(_folder, "library", "models.lib");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static Project Make(params ProjectModel[] models) => new("p")
    {
        Schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Top") { Parameters = [new("R", "1M") { Comment = "load" }, new("C", "{R*2}")] }) with { Models = [.. models] },
    };

    private static ProjectModel Diode(string text = ".model DX D(IS=1f)") => new("DX", text);

    private static int Version(string file) => (int)JsonNode.Parse(File.ReadAllText(file))!["version"]!;

    [Fact]
    public void Only_a_project_with_an_analysis_older_versions_do_not_know_is_written_as_version_4()
    {
        ProjectStore.Save(Make() with { Profiles = [new("a", new OperatingPoint())] }, ProjectFile);
        Assert.Equal(1, Version(ProjectFile));

        ProjectStore.Save(Make() with { Profiles = [new("a", new TransferFunction("V(out)", "V1"))] }, ProjectFile);
        Assert.Equal(4, Version(ProjectFile));
        Assert.Empty(ProjectStore.Load(ProjectFile).Diagnostics);

        ProjectStore.Save(Make() with { Profiles = [new("a", new SParameters(AcSweepType.Decade, 10, new(1e6), new(1e9)))] }, ProjectFile);
        Assert.Equal(4, Version(ProjectFile));
    }

    [Fact]
    public void Parameters_and_models_round_trip()
    {
        var saved = ProjectStore.Save(Make(Diode(), new("amp", "* gain\n.subckt amp a b\nR1 a b 1\n.ends", true)), ProjectFile);

        var result = ProjectStore.Load(ProjectFile);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(saved.Schematic, result.Project!.Schematic);
        Assert.Equal(".model DX D(IS=1f)\n\n* gain\n.subckt amp a b\nR1 a b 1\n.ends\n", File.ReadAllText(ModelsFile));
        Assert.Equal(2, Version(ProjectFile));
        Assert.Equal(2, Version(Path.Combine(_folder, "sheets", "top.msch")));
    }

    [Fact]
    public void Couplings_round_trip_and_older_versions_do_not_open_them()
    {
        ComponentInstance L(string name) => new(ObjectId.NewId(), ComponentRef.Parse("melange-basic:inductor"), name, default);
        var (one, two) = (L("L1"), L("L2"));
        var sheet = new Sheet(ObjectId.NewId(), "Top") { Couplings = [new(ObjectId.NewId(), "K1", [two.Id, one.Id], "{k}")] }.With([one, two]);
        var text = SheetSerializer.Write(sheet);

        var read = SheetSerializer.Read(text);

        Assert.Equal(sheet, read.Sheet);
        Assert.Equal(text, SheetSerializer.Write(read.Sheet, read.Preserved));
        Assert.Equal(3, (int)JsonNode.Parse(text)!["version"]!);
        Assert.Throws<InvalidFileException>(() => SheetSerializer.Read(text.Replace("{k}", "2", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_project_without_them_is_still_the_first_version()
    {
        ProjectStore.Save(new Project("p") { Schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Top")) }, ProjectFile);

        Assert.Equal(1, Version(ProjectFile));
        Assert.Equal(1, Version(Path.Combine(_folder, "sheets", "top.msch")));
        Assert.False(File.Exists(ModelsFile));
    }

    [Fact]
    public void A_file_that_is_there_already_is_not_overwritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelsFile)!);
        File.WriteAllText(ModelsFile, "mine");

        var saved = ProjectStore.Save(Make(Diode()), ProjectFile);

        Assert.Equal("mine", File.ReadAllText(ModelsFile));
        Assert.NotEqual("library/models.lib", saved.ModelsPath);
        Assert.Equal(Diode(), Assert.Single(ProjectStore.Load(ProjectFile).Project!.Schematic.Models));
    }

    [Fact]
    public void Directives_of_an_older_project_move_when_it_is_opened()
    {
        var sheet = new Sheet(ObjectId.NewId(), "Top").With(new Directive(ObjectId.NewId(), GridPoint.Origin, ".param R=1M\n.model DX D(IS=1f)"));
        ProjectStore.Save(new Project("p") { Schematic = SchematicDocument.Empty.AddSheet(sheet) }, ProjectFile);
        var before = File.ReadAllText(Path.Combine(_folder, "sheets", "top.msch"));

        var result = ProjectStore.Load(ProjectFile);

        var note = Assert.Single(result.Diagnostics);
        Assert.Equal(ProjectStore.MovedDefinitionsCode, note.Code);
        Assert.Contains("DX", note.Message, StringComparison.Ordinal);
        var top = Assert.Single(result.Project!.Schematic.Sheets);
        Assert.Empty(top.Directives);
        Assert.Equal([new("R", "1m")], top.Parameters);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_folder, "sheets", "top.msch"))); // only a save changes files
        ProjectStore.Save(result.Project, ProjectFile);
        Assert.Empty(ProjectStore.Load(ProjectFile).Diagnostics);
    }

    [Fact]
    public void A_missing_models_file_is_an_error_and_other_text_in_it_is_kept()
    {
        ProjectStore.Save(Make(Diode()), ProjectFile);
        File.AppendAllText(ModelsFile, "\n.func f(x) {x*2}\n");
        var result = ProjectStore.Load(ProjectFile);
        Assert.Empty(result.Diagnostics);
        ProjectStore.Save(result.Project!, ProjectFile);
        Assert.Contains(".func f(x) {x*2}", File.ReadAllText(ModelsFile), StringComparison.Ordinal);

        File.WriteAllText(ModelsFile, "only words");
        Assert.Equal(ProjectStore.IgnoredTextCode, Assert.Single(ProjectStore.Load(ProjectFile).Diagnostics).Code);

        File.Delete(ModelsFile);
        Assert.Null(ProjectStore.Load(ProjectFile).Project);
    }

    private static ProjectPart Part(string reference = "models:a.lib/LM1") =>
        new(ComponentRef.Parse(reference), PartFile.Write(reference, new ComponentDefinition("models", "x", "D", [new("A", GridPoint.Origin), new("K", new(0, 64))], [], "{name} {nodes} LM1") { ModelText = () => ".model LM1 D" }, null));

    [Fact]
    public void Parts_have_a_file_each_and_only_older_versions_miss_out()
    {
        var project = Make();
        project = project with { Schematic = project.Schematic with { Parts = [Part(), Part("models:b.lib/LM1")] } };

        var saved = ProjectStore.Save(project, ProjectFile);

        Assert.Equal(3, Version(ProjectFile));
        Assert.Equal(["library/parts/lm1.mpart", "library/parts/lm1_2.mpart"], saved.PartPaths.Values.Order(StringComparer.Ordinal));
        var loaded = ProjectStore.Load(ProjectFile);
        Assert.Empty(loaded.Diagnostics);
        Assert.Equal(project.Schematic, loaded.Project!.Schematic);

        // Removed, and back again.
        saved = ProjectStore.Save(loaded.Project with { Schematic = project.Schematic with { Parts = [] } }, ProjectFile);
        Assert.Empty(saved.PartPaths);
        Assert.Equal(1, Version(ProjectFile));
        Assert.Equal(["library/parts/lm1.mpart"], ProjectStore.Save(saved with { Schematic = project.Schematic with { Parts = [Part()] } }, ProjectFile).PartPaths.Values);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData(null)]
    public void A_part_that_cannot_be_read_keeps_the_project_closed(string? text)
    {
        var project = Make();
        ProjectStore.Save(project with { Schematic = project.Schematic with { Parts = [Part()] } }, ProjectFile);
        var file = Path.Combine(_folder, "library", "parts", "lm1.mpart");
        if (text is null)
        {
            File.Delete(file);
        }
        else
        {
            File.WriteAllText(file, text);
        }

        var result = ProjectStore.Load(ProjectFile);

        Assert.Null(result.Project);
        Assert.Contains("lm1.mpart", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../models.lib")]
    [InlineData("/etc/passwd")]
    public void The_models_file_must_be_in_the_project(string path)
    {
        ProjectStore.Save(Make(Diode()), ProjectFile);
        var json = JsonNode.Parse(File.ReadAllText(ProjectFile))!;
        json["models"] = path;
        File.WriteAllText(ProjectFile, json.ToJsonString());

        Assert.Null(ProjectStore.Load(ProjectFile).Project);
    }
}
