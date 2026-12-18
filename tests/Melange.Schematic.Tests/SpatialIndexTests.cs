using System.Diagnostics;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Spatial;

namespace Melange.Schematic.Tests;

public class SpatialIndexTests
{
    private static readonly ComponentRef Resistor = ComponentRef.Parse("melange-basic:resistor");

    // Components are 32 wide and 64 tall from their origin, like a vertical two-pin part.
    private static readonly SheetGeometry Geometry = new(c => new GridRect(c.Position + new GridPoint(-16, 0), c.Position + new GridPoint(16, 64)));

    private static ComponentInstance Part(int x, int y) => new(ObjectId.NewId(), Resistor, "R", new GridPoint(x, y));

    private static Wire Wire(int ax, int ay, int bx, int by) => new(ObjectId.NewId(), new GridPoint(ax, ay), new GridPoint(bx, by));

    private static GridRect Rect(int x1, int y1, int x2, int y2) => new(new GridPoint(x1, y1), new GridPoint(x2, y2));

    private static Sheet SheetWith(params SheetObject[] items) => new Sheet(ObjectId.NewId(), "Main").With(items);

    [Fact]
    public void Hit_test_returns_topmost_first()
    {
        var wire = Wire(-64, 32, 64, 32);
        var part = Part(0, 0);
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(0, 32), "OUT");
        var index = new SpatialIndex(SheetWith(wire, part, label), Geometry);

        Assert.Equal([label.Id, part.Id, wire.Id], index.HitTest(new GridPoint(0, 32), 2));
        Assert.Equal([part.Id], index.HitTest(new GridPoint(10, 10), 2));
        Assert.Empty(index.HitTest(new GridPoint(100, 100), 2));
    }

    [Fact]
    public void Newer_objects_are_on_top_within_a_layer()
    {
        var older = Part(0, 0);
        var newer = Part(8, 0);
        var index = new SpatialIndex(SheetWith(newer, older), Geometry);

        Assert.Equal([newer.Id, older.Id], index.HitTest(new GridPoint(4, 4), 0));
    }

    [Fact]
    public void A_diagonal_wire_is_hit_only_near_its_line()
    {
        var wire = Wire(0, 0, 160, 160);
        var index = new SpatialIndex(SheetWith(wire), Geometry);

        Assert.Single(index.HitTest(new GridPoint(82, 78), 4));
        Assert.Empty(index.HitTest(new GridPoint(150, 10), 4));
        Assert.Empty(index.HitTest(new GridPoint(170, 170), 4));
        Assert.Single(index.HitTest(new GridPoint(162, 162), 4));
    }

    [Fact]
    public void Inside_needs_the_whole_object_touching_needs_any_part()
    {
        var part = Part(0, 0);
        var wire = Wire(0, 64, 256, 64);
        var diagonal = Wire(200, 0, 300, 100);
        var index = new SpatialIndex(SheetWith(part, wire, diagonal), Geometry);

        Assert.Equal([part.Id], index.Inside(Rect(-20, -4, 20, 70)));
        Assert.Equal(new[] { part.Id, wire.Id }.Order(), index.Touching(Rect(-20, -4, 20, 70)));

        // The box overlaps the diagonal wire's bounds but not the wire itself.
        Assert.Empty(index.Touching(Rect(280, 0, 300, 20)));
        Assert.Equal([diagonal.Id], index.Touching(Rect(240, 30, 260, 50)));
    }

    [Fact]
    public void Visible_is_in_drawing_order()
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(0, 0), "A");
        var wire = Wire(0, 0, 32, 0);
        var part = Part(0, 0);
        var index = new SpatialIndex(SheetWith(label, wire, part), Geometry);

        Assert.Equal([wire.Id, part.Id, label.Id], index.Visible(Rect(-100, -100, 100, 100)));
        Assert.Empty(index.Visible(Rect(1000, 1000, 2000, 2000)));
    }

    [Fact]
    public void Negative_coordinates_and_huge_objects_are_found()
    {
        var far = Part(-100_000, -100_000);
        var huge = Wire(-1_000_000, 5, 1_000_000, 5);
        var index = new SpatialIndex(SheetWith(far, huge), Geometry);

        Assert.Equal([far.Id], index.HitTest(new GridPoint(-100_000, -99_990), 0));
        Assert.Equal([huge.Id], index.HitTest(new GridPoint(123_456, 5), 0));
        Assert.Equal(new[] { far.Id, huge.Id }.Order(), index.Visible(Rect(-int.MaxValue / 2, -int.MaxValue / 2, int.MaxValue / 2, int.MaxValue / 2)).Order());
    }

    [Fact]
    public void Components_without_bounds_get_one_snap_step_around_their_origin()
    {
        var part = Part(0, 0);
        var index = new SpatialIndex(SheetWith(part), new SheetGeometry());

        Assert.Equal(Rect(-16, -16, 16, 16), index.ShapeOf(part.Id)!.Value.Bounds);
    }

    [Fact]
    public void Update_follows_moves_adds_and_removes()
    {
        var part = Part(0, 0);
        var wire = Wire(0, 64, 64, 64);
        var sheet = SheetWith(part, wire);
        var index = new SpatialIndex(sheet, Geometry);

        var moved = sheet.With(part.Translate(new GridPoint(1000, 0)));
        index.Update(moved);
        Assert.Empty(index.HitTest(new GridPoint(0, 10), 0));
        Assert.Equal([part.Id], index.HitTest(new GridPoint(1000, 10), 0));

        var extra = Part(500, 500);
        index.Update(moved.With(extra).Without([wire.Id]));
        Assert.Equal(2, index.Count);
        Assert.Empty(index.HitTest(new GridPoint(32, 64), 0));
        Assert.Equal([extra.Id], index.HitTest(new GridPoint(500, 520), 0));
    }

    [Fact]
    public void Index_after_random_edits_matches_a_fresh_index()
    {
        var random = new Random(1234);
        var sheet = new Sheet(ObjectId.NewId(), "Main");
        var index = new SpatialIndex(sheet, Geometry, cellSize: 64);

        for (var step = 0; step < 400; step++)
        {
            var ids = sheet.Objects.Keys.ToList();
            switch (random.Next(4))
            {
                case 0 or 1:
                    sheet = sheet.With(RandomObject(random));
                    break;
                case 2 when ids.Count > 0:
                    var item = sheet.Objects[ids[random.Next(ids.Count)]];
                    sheet = sheet.With(item.Translate(new GridPoint(random.Next(-40, 40) * 16, random.Next(-40, 40) * 16)));
                    break;
                case 3 when ids.Count > 0:
                    sheet = sheet.Without([ids[random.Next(ids.Count)]]);
                    break;
            }

            index.Update(sheet);
            if (step % 20 == 0)
            {
                AssertSameAnswers(new SpatialIndex(sheet, Geometry, cellSize: 64), index, random);
            }
        }

        Assert.Equal(sheet.Objects.Count, index.Count);
        AssertSameAnswers(new SpatialIndex(sheet, Geometry, cellSize: 64), index, random);
    }

    [Fact]
    public void Queries_on_a_large_sheet_are_fast()
    {
        var random = new Random(42);
        var items = new List<SheetObject>();
        for (var i = 0; i < 2000; i++)
        {
            items.Add(Part(random.Next(0, 400) * 16, random.Next(0, 400) * 16));
        }

        for (var i = 0; i < 5000; i++)
        {
            var x = random.Next(0, 400) * 16;
            var y = random.Next(0, 400) * 16;
            items.Add(random.Next(2) == 0 ? Wire(x, y, x + (random.Next(1, 8) * 16), y) : Wire(x, y, x, y + (random.Next(1, 8) * 16)));
        }

        var index = new SpatialIndex(SheetWith([.. items]), Geometry);
        const int Queries = 1000;

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < Queries; i++)
        {
            var x = random.Next(0, 6400);
            var y = random.Next(0, 6400);
            index.HitTest(new GridPoint(x, y), 4);
            index.Touching(Rect(x, y, x + 160, y + 160));
        }

        watch.Stop();

        // The goal is well under 1 ms per query; the bound is loose so slow CI machines pass.
        var perQuery = watch.Elapsed.TotalMilliseconds / (2 * Queries);
        Assert.True(perQuery < 1, $"{perQuery:F3} ms per query");
    }

    private static SheetObject RandomObject(Random random)
    {
        int X() => random.Next(-100, 100) * 16;
        return random.Next(4) switch
        {
            0 => Part(X(), X()),
            1 => Wire(X(), X(), X(), X()),
            2 => new NetLabel(ObjectId.NewId(), new GridPoint(X(), X()), "N"),
            _ => new TextItem(ObjectId.NewId(), new GridPoint(X(), X()), "t"),
        };
    }

    private static void AssertSameAnswers(SpatialIndex expected, SpatialIndex actual, Random random)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < 50; i++)
        {
            var x = random.Next(-2000, 2000);
            var y = random.Next(-2000, 2000);
            var rect = Rect(x, y, x + random.Next(0, 800), y + random.Next(0, 800));
            Assert.Equal(expected.HitTest(new GridPoint(x, y), 8), actual.HitTest(new GridPoint(x, y), 8));
            Assert.Equal(expected.Inside(rect), actual.Inside(rect));
            Assert.Equal(expected.Touching(rect), actual.Touching(rect));
            Assert.Equal(expected.Visible(rect), actual.Visible(rect));
        }
    }
}
