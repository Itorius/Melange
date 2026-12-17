using System.Text.Json.Nodes;
using Melange.Core;
using Melange.Schematic;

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
            Schematic = SchematicDocument.Empty.AddSheet(Samples.Sheet()).AddSheet(second),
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
        json["version"] = 2;
        File.WriteAllText(ProjectFile, json.ToJsonString());

        var result = ProjectStore.Load(ProjectFile);

        Assert.NotNull(result.Project);
        Assert.True(result.IsReadOnly);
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
