using System.Text.Json.Nodes;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.IO.Json;
using Melange.Schematic;

namespace Melange.IO.Tests;

public class SheetSerializerTests
{
    [Fact]
    public void Every_object_type_round_trips()
    {
        var sheet = Samples.Sheet();

        var read = SheetSerializer.Read(SheetSerializer.Write(sheet));

        Assert.Equal(sheet, read.Sheet);
        Assert.False(read.IsNewerVersion);
        Assert.True(read.Preserved.IsEmpty);
    }

    [Fact]
    public void A_plain_label_is_written_as_before()
    {
        var labels = JsonNode.Parse(SheetSerializer.Write(Samples.Sheet()))!["labels"]!.AsArray();

        var plain = labels.Single(l => (string)l!["name"]! == "out")!.AsObject();
        Assert.Equal(["id", "anchor", "name", "scope"], plain.Select(p => p.Key));
        var turned = labels.Single(l => (string)l!["name"]! == "VCC")!;
        Assert.Equal("top-right", (string)turned["origin"]!);
        Assert.True((bool)turned["vertical"]!);
    }

    [Fact]
    public void A_sheet_with_a_bus_is_not_opened_by_older_versions()
    {
        static Sheet With(SheetObject item) => new Sheet(ObjectId.NewId(), "s").With([item]);
        static int VersionOf(Sheet sheet) => (int)JsonNode.Parse(SheetSerializer.Write(sheet))!["version"]!;

        var tap = With(new BusTap(ObjectId.NewId(), GridPoint.Origin, new GridPoint(16, 16), "7:4"));
        var graphic = With(new BusTap(ObjectId.NewId(), GridPoint.Origin, new GridPoint(16, 16), null));
        Assert.Equal(tap, SheetSerializer.Read(SheetSerializer.Write(tap)).Sheet);
        Assert.Equal(graphic, SheetSerializer.Read(SheetSerializer.Write(graphic)).Sheet);
        Assert.Equal((4, 4), (VersionOf(tap), VersionOf(graphic)));
        Assert.Equal((4, 1), (VersionOf(With(new NetLabel(ObjectId.NewId(), GridPoint.Origin, "D[7:0]"))), VersionOf(With(new NetLabel(ObjectId.NewId(), GridPoint.Origin, "D[7]")))));
    }

    [Fact]
    public void Saving_an_unchanged_sheet_gives_the_same_bytes()
    {
        var text = SheetSerializer.Write(Samples.Sheet());
        var read = SheetSerializer.Read(text);

        Assert.Equal(text, SheetSerializer.Write(read.Sheet, read.Preserved));
    }

    [Fact]
    public void Output_is_sorted_pretty_printed_with_LF()
    {
        var sheet = Samples.Sheet();
        var text = SheetSerializer.Write(sheet);

        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.EndsWith("}\n", text, StringComparison.Ordinal);
        Assert.StartsWith("{\n  \"format\": \"melange.schematic\",\n  \"version\": 1,", text, StringComparison.Ordinal);
        Assert.Contains("\"position\": [\n        320,\n        160\n      ]", text, StringComparison.Ordinal);
        Assert.Contains("≈", text, StringComparison.Ordinal); // not escaped

        var ids = JsonNode.Parse(text)!["components"]!.AsArray().Select(c => (string)c!["id"]!).ToList();
        Assert.Equal(ids.Order(StringComparer.Ordinal), ids);
    }

    [Fact]
    public void Unknown_properties_survive_a_round_trip()
    {
        var sheet = Samples.Sheet();
        var json = JsonNode.Parse(SheetSerializer.Write(sheet))!.AsObject();
        json["futureTopLevel"] = new JsonObject { ["x"] = 1 };
        json["wires"]![0]!.AsObject()["thickness"] = 2;

        var read = SheetSerializer.Read(json.ToJsonString());
        var written = JsonNode.Parse(SheetSerializer.Write(read.Sheet, read.Preserved))!;

        Assert.Equal(1, (int)written["futureTopLevel"]!["x"]!);
        Assert.Equal(2, (int)written["wires"]![0]!["thickness"]!);
    }

    [Fact]
    public void Newer_version_is_flagged()
    {
        var json = JsonNode.Parse(SheetSerializer.Write(Samples.Sheet()))!.AsObject();
        json["version"] = 99;

        Assert.True(SheetSerializer.Read(json.ToJsonString()).IsNewerVersion);
    }

    [Fact]
    public void Migrations_run_in_order_and_bump_the_version()
    {
        // A made-up version 0 that called labels "flags".
        var root = new JsonObject { ["format"] = SheetSerializer.Format, ["version"] = 0, ["flags"] = new JsonArray() };

        new MigrationChain([new RenameFlags()]).Upgrade(root, SheetSerializer.Format, 0, 1);

        Assert.Equal(1, (int)root["version"]!);
        Assert.NotNull(root["labels"]);
        Assert.Null(root["flags"]);
    }

    [Fact]
    public void Missing_migration_step_is_an_error()
    {
        var root = new JsonObject { ["version"] = 0 };

        var e = Assert.Throws<InvalidFileException>(() => MigrationChain.None.Upgrade(root, SheetSerializer.Format, 0, 1));
        Assert.Equal("$.version", e.JsonPath);
    }

    [Theory]
    [InlineData("not json", "$")]
    [InlineData("[]", "$")]
    [InlineData("""{"format":"melange.project","version":1}""", "$.format")]
    [InlineData("""{"format":"melange.schematic","version":1,"id":"bad","name":"x"}""", "$.id")]
    [InlineData("""{"format":"melange.schematic","version":1,"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C0","name":"x","wires":[{"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C1","a":[0],"b":[1,1]}]}""", "$.wires[0].a")]
    [InlineData("""{"format":"melange.schematic","version":1,"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C0","name":"x","labels":[{"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C1","anchor":[0,0],"name":"a","scope":"planet"}]}""", "$.labels[0].scope")]
    [InlineData("""{"format":"melange.schematic","version":1,"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C0","name":"x","components":[{"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C1","definition":"nocolon","designator":"R1","position":[0,0]}]}""", "$.components[0].definition")]
    [InlineData("""{"format":"melange.schematic","version":1,"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C0","name":"x","wires":[{"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C1","a":[0,0],"b":[1,1]}],"texts":[{"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C1","anchor":[0,0],"text":"t"}]}""", "$.texts[0].id")]
    public void Malformed_files_report_where(string text, string path)
    {
        var e = Assert.Throws<InvalidFileException>(() => SheetSerializer.Read(text));

        Assert.Equal(path, e.JsonPath);
    }

    [Fact]
    public void Missing_optional_fields_take_defaults()
    {
        var read = SheetSerializer.Read("""
            {"format":"melange.schematic","version":1,"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C0","name":"x",
             "components":[{"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C1","definition":"a:b","designator":"R1","position":[0,0]}],
             "labels":[{"id":"01JFX5T2M8Q7Z3K1R4V6N9B2C2","anchor":[0,0],"name":"n"}]}
            """);

        var component = Assert.Single(read.Sheet.Components);
        Assert.Equal(Melange.Core.Geometry.Orientation.R0, component.Orientation);
        Assert.Empty(component.Properties);
        Assert.Equal(LabelScope.Local, Assert.Single(read.Sheet.Labels).Scope);
    }

    private sealed class RenameFlags : IMigration
    {
        public string Format => SheetSerializer.Format;

        public int FromVersion => 0;

        public void Apply(JsonObject document)
        {
            if (document["flags"] is { } flags)
            {
                document.Remove("flags");
                document["labels"] = flags;
            }
        }
    }
}
