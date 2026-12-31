using System.Text.Json.Nodes;
using Melange.Core;
using Melange.IO.Json;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.IO.Tests;

public sealed class ProjectStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    private string ProjectFile => Path.Combine(_folder, "rc.mproj");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static Project Sample()
    {
        var second = new Sheet(ObjectId.NewId(), "Power Stage/2");
        return new Project("rc")
        {
            Schematic = new MoveDefinitions().Apply(SchematicDocument.Empty.AddSheet(Samples.Sheet()).AddSheet(second)),
            Profiles = [.. Samples.Profiles()],
            PreferredSimulator = "ltspice",
        };
    }

    [Fact]
    public void Project_round_trips_through_a_folder()
    {
        var saved = ProjectStore.Save(Sample(), ProjectFile);

        var result = ProjectStore.Load(ProjectFile);

        Assert.Empty(result.Diagnostics);
        Assert.False(result.IsReadOnly);
        var project = result.Project!;
        Assert.Equal("rc", project.Name);
        Assert.Equal(saved.Schematic, project.Schematic);
        Assert.Equal(saved.Profiles, project.Profiles);
        Assert.Equal("ltspice", project.PreferredSimulator);
        Assert.Equal(["sheets/top.msch", "sheets/power_stage_2.msch"], project.Schematic.Sheets.Select(s => project.SheetPaths[s.Id]));
    }

    [Fact]
    public void Load_then_save_is_byte_identical()
    {
        ProjectStore.Save(Sample(), ProjectFile);
        var before = Snapshot();

        ProjectStore.Save(ProjectStore.Load(ProjectFile).Project!, ProjectFile);

        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void Every_profile_type_round_trips()
    {
        var content = new ProjectFileContent("p", ["sheets/a.msch"], [.. Samples.Profiles()], null, PreservedJson.Empty, false);

        var read = ProjectSerializer.Read(ProjectSerializer.Write(content));

        Assert.Equal(content.Profiles, read.Profiles);
        Assert.Equal(content.SheetPaths, read.SheetPaths);
        Assert.Contains("\"stop\": \"1m\"", ProjectSerializer.Write(content), StringComparison.Ordinal);
        Assert.Contains("\"stop\": \"10meg\"", ProjectSerializer.Write(content), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[{ "spacing": "lin", "start": "1", "stop": "2", "increment": "1" }]""")]
    [InlineData("""[{ "param": "R", "source": "V1", "spacing": "lin", "start": "1", "stop": "2", "increment": "1" }]""")]
    [InlineData("""[{ "param": "R", "spacing": "sideways" }]""")]
    [InlineData("""[{ "param": "R", "spacing": "list", "values": ["1k", "lots"] }]""")]
    [InlineData("""{ "param": "R" }""")]
    public void Broken_sweeps_are_a_diagnostic_not_a_crash(string sweeps)
    {
        var json = $$"""{ "format": "{{ProjectSerializer.Format}}", "version": 1, "name": "p", "sheets": [], "profiles": [{ "name": "a", "analysis": { "type": "op" }, "sweeps": {{sweeps}} }] }""";

        var e = Assert.Throws<InvalidFileException>(() => ProjectSerializer.Read(json));
        Assert.StartsWith("$.profiles[0].sweeps", e.JsonPath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[{ "type": "max", "vector": "V(out)" }]""")]
    [InlineData("""[{ "name": "m", "type": "median", "vector": "V(out)" }]""")]
    [InlineData("""[{ "name": "m", "type": "find", "vector": "V(out)", "at": "1m", "when": { "vector": "V(in)", "level": "1", "edge": "rise" } }]""")]
    [InlineData("""[{ "name": "m", "type": "interval", "trig": { "vector": "V(in)", "level": "1", "edge": "up" }, "targ": { "vector": "V(in)", "level": "1", "edge": "rise" } }]""")]
    [InlineData("""[{ "name": "m", "type": "interval", "trig": { "vector": "V(in)", "level": "1", "edge": "rise", "occurrence": "first" }, "targ": { "vector": "V(in)", "level": "1", "edge": "rise" } }]""")]
    public void Broken_measurements_are_a_diagnostic_not_a_crash(string measurements)
    {
        var json = $$"""{ "format": "{{ProjectSerializer.Format}}", "version": 1, "name": "p", "sheets": [], "profiles": [{ "name": "a", "analysis": { "type": "op" }, "measurements": {{measurements}} }] }""";

        var e = Assert.Throws<InvalidFileException>(() => ProjectSerializer.Read(json));
        Assert.StartsWith("$.profiles[0].measurements", e.JsonPath, StringComparison.Ordinal);
    }

    [Fact]
    public void Plot_layouts_round_trip_and_unreadable_ones_are_dropped()
    {
        var profile = Samples.Profiles().First().Name;
        var layout = new PlotLayout("Transient Analysis", ["V(out)", "V(out)*2"], XLogarithmic: true) { Expressions = ["V(out)*2", "db(V(out))"], StackedAxes = false, Nyquist = true, Spectrum = new SpectrumLayout("FlatTop", Start: 1e-3, Fundamental: 1e3) };
        ProjectStore.Save(Sample() with { PlotLayouts = Sample().PlotLayouts.Add(profile, layout).Add("Gone", layout) }, ProjectFile);

        var loaded = ProjectStore.Load(ProjectFile).Project!;
        Assert.Equal(layout, loaded.PlotLayouts[profile]);
        Assert.False(loaded.PlotLayouts.ContainsKey("Gone"));

        var json = JsonNode.Parse(File.ReadAllText(ProjectFile))!.AsObject();
        json["plotLayouts"]!["Broken"] = 42;
        json["plotLayouts"]![profile]!["vectors"]!.AsArray().Add(7);
        json["plotLayouts"]![profile]!["expressions"]!.AsArray().Add(7);
        File.WriteAllText(ProjectFile, json.ToJsonString());

        var result = ProjectStore.Load(ProjectFile);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(layout, result.Project!.PlotLayouts[profile]);
        Assert.False(result.Project.PlotLayouts.ContainsKey("Broken"));
    }

    [Fact]
    public void Kept_result_files_are_saved_relative_to_the_project_and_unreadable_ones_are_dropped()
    {
        var inside = Path.Combine(_folder, "measured", "bench.raw");
        var outside = Path.Combine(Path.GetDirectoryName(_folder)!, "elsewhere.raw");
        ProjectStore.Save(Sample() with { ResultFiles = [inside, outside] }, ProjectFile);

        var json = JsonNode.Parse(File.ReadAllText(ProjectFile))!.AsObject();
        Assert.Equal(["measured/bench.raw", "../elsewhere.raw"], json["resultFiles"]!.AsArray().Select(f => f!.GetValue<string>()));
        Assert.Equal([inside, outside], ProjectStore.Load(ProjectFile).Project!.ResultFiles);

        json["resultFiles"]!.AsArray().Add(7);
        File.WriteAllText(ProjectFile, json.ToJsonString());
        Assert.Equal([inside, outside], ProjectStore.Load(ProjectFile).Project!.ResultFiles);
    }

    [Fact]
    public void Named_expressions_are_saved_in_order_and_unreadable_ones_are_dropped()
    {
        ProjectStore.Save(Sample(), ProjectFile);
        Assert.DoesNotContain("\"expressions\"", File.ReadAllText(ProjectFile), StringComparison.Ordinal);
        NamedExpression[] named = [new("gain", "V(out)/V(in)"), new("loss", "1/gain")];
        ProjectStore.Save(Sample() with { Expressions = [.. named] }, ProjectFile);
        Assert.Equal(named, ProjectStore.Load(ProjectFile).Project!.Expressions);

        var json = JsonNode.Parse(File.ReadAllText(ProjectFile))!.AsObject();
        json["expressions"]!.AsArray().Add(7);
        json["expressions"]!.AsArray().Add(new JsonObject { ["name"] = "GAIN", ["formula"] = "2" });
        File.WriteAllText(ProjectFile, json.ToJsonString());
        Assert.Equal(named, ProjectStore.Load(ProjectFile).Project!.Expressions);
    }

    [Fact]
    public void Unknown_project_properties_survive_load_and_save()
    {
        ProjectStore.Save(Sample(), ProjectFile);
        var json = JsonNode.Parse(File.ReadAllText(ProjectFile))!.AsObject();
        json["plots"] = new JsonArray("V(out)");
        json["profiles"]![0]!.AsObject()["color"] = "red";
        File.WriteAllText(ProjectFile, json.ToJsonString());

        ProjectStore.Save(ProjectStore.Load(ProjectFile).Project!, ProjectFile);

        var saved = JsonNode.Parse(File.ReadAllText(ProjectFile))!;
        Assert.Equal("V(out)", (string)saved["plots"]![0]!);
        Assert.Equal("red", (string)saved["profiles"]![0]!["color"]!);
    }

    [Fact]
    public void Newer_project_opens_read_only_with_a_warning()
    {
        ProjectStore.Save(Sample(), ProjectFile);
        var json = JsonNode.Parse(File.ReadAllText(ProjectFile))!.AsObject();
        json["version"] = ProjectSerializer.Version + 1;
        File.WriteAllText(ProjectFile, json.ToJsonString());

        var result = ProjectStore.Load(ProjectFile);

        Assert.NotNull(result.Project);
        Assert.True(result.IsReadOnly);
        Assert.True(result.Project!.IsReadOnly);
        Assert.Equal(ProjectStore.NewerVersionCode, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Missing_or_broken_sheet_is_an_error()
    {
        ProjectStore.Save(Sample(), ProjectFile);
        File.Delete(Path.Combine(_folder, "sheets", "top.msch"));
        File.WriteAllText(Path.Combine(_folder, "sheets", "power_stage_2.msch"), "{ broken");

        var result = ProjectStore.Load(ProjectFile);

        Assert.Null(result.Project);
        Assert.Equal([ProjectStore.MissingFileCode, ProjectStore.InvalidFileCode], result.Diagnostics.Select(d => d.Code));
        Assert.All(result.Diagnostics, d => Assert.NotNull(d.Location?.File));
    }

    [Theory]
    [InlineData("../outside.msch")]
    [InlineData("sheets/../../outside.msch")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("C:outside.msch")]
    public void Sheet_paths_outside_the_project_are_rejected(string path)
    {
        ProjectStore.Save(Sample(), ProjectFile);
        var json = JsonNode.Parse(File.ReadAllText(ProjectFile))!.AsObject();
        json["sheets"] = new JsonArray(path);
        File.WriteAllText(ProjectFile, json.ToJsonString());

        var result = ProjectStore.Load(ProjectFile);

        Assert.Null(result.Project);
        Assert.Contains("inside the project folder", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_refuses_a_sheet_path_outside_the_project()
    {
        var project = Sample();
        project = project with { SheetPaths = project.SheetPaths.Add(project.Schematic.Sheets[0].Id, "../escape.msch") };

        Assert.Throws<InvalidOperationException>(() => ProjectStore.Save(project, ProjectFile));
        Assert.False(File.Exists(Path.Combine(_folder, "..", "escape.msch")));
    }

    [Fact]
    public void Save_refuses_a_read_only_project()
    {
        Assert.Throws<InvalidOperationException>(() => ProjectStore.Save(Sample() with { IsReadOnly = true }, ProjectFile));
        Assert.False(File.Exists(ProjectFile));
    }

    [Fact]
    public void Ids_shared_between_sheets_are_an_error()
    {
        ProjectStore.Save(Sample(), ProjectFile);
        var sheetFile = Path.Combine(_folder, "sheets", "top.msch");
        var copy = JsonNode.Parse(File.ReadAllText(sheetFile))!.AsObject();
        copy["id"] = ObjectId.NewId().ToString();
        File.WriteAllText(Path.Combine(_folder, "sheets", "copy.msch"), copy.ToJsonString());
        var json = JsonNode.Parse(File.ReadAllText(ProjectFile))!.AsObject();
        json["sheets"]!.AsArray().Add("sheets/copy.msch");
        File.WriteAllText(ProjectFile, json.ToJsonString());

        var result = ProjectStore.Load(ProjectFile);

        Assert.Null(result.Project);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("another sheet already uses", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"" : "1k"}""")]
    [InlineData("""{"R" : "1k", "r": "2k"}""")]
    public void Bad_property_names_are_a_diagnostic_not_a_crash(string properties)
    {
        ProjectStore.Save(Sample(), ProjectFile);
        var sheetFile = Path.Combine(_folder, "sheets", "top.msch");
        var json = JsonNode.Parse(File.ReadAllText(sheetFile))!.AsObject();
        json["components"]![0]!.AsObject()["properties"] = JsonNode.Parse(properties);
        File.WriteAllText(sheetFile, json.ToJsonString());

        var result = ProjectStore.Load(ProjectFile);

        Assert.Null(result.Project);
        Assert.Equal(ProjectStore.InvalidFileCode, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Duplicate_json_keys_are_a_diagnostic_not_a_crash()
    {
        ProjectStore.Save(Sample(), ProjectFile);
        File.WriteAllText(ProjectFile, File.ReadAllText(ProjectFile).Replace("\"name\": \"rc\"", "\"name\": \"rc\", \"name\": \"rc2\"", StringComparison.Ordinal));

        var result = ProjectStore.Load(ProjectFile);

        Assert.Equal(ProjectStore.InvalidFileCode, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Reserved_device_names_are_avoided()
    {
        var project = new Project("p") { Schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "CON")) };

        var saved = ProjectStore.Save(project, ProjectFile);

        Assert.Equal("sheets/con_.msch", saved.SheetPaths.Values.Single());
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Missing_project_file_is_an_error()
    {
        var result = ProjectStore.Load(ProjectFile);

        Assert.Null(result.Project);
        Assert.Equal(ProjectStore.MissingFileCode, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Sheets_with_the_same_name_get_distinct_files()
    {
        var project = new Project("p")
        {
            Schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "A")).AddSheet(new Sheet(ObjectId.NewId(), "a")),
        };

        var saved = ProjectStore.Save(project, ProjectFile);

        Assert.Equal(["sheets/a.msch", "sheets/a_2.msch"], saved.Schematic.Sheets.Select(s => saved.SheetPaths[s.Id]));
    }

    private Dictionary<string, byte[]> Snapshot() =>
        Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
}
