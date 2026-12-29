using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Connectivity;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Tests;

public class WireRouterTests
{
    private static readonly ComponentRef Resistor = ComponentRef.Parse("test:resistor");

    /// <summary>Two pins, 64 apart, on a body that is 32 wide.</summary>
    private sealed class Resolver : IPinResolver
    {
        public ResolvedPins? Resolve(ComponentInstance component) => new([new("1", GridPoint.Origin), new("2", new GridPoint(0, 64))]);
    }

    private static GridRect? Body(ComponentInstance part) =>
        new GridRect(part.Orientation.Apply(new GridPoint(-16, 0)) + part.Position, part.Orientation.Apply(new GridPoint(16, 64)) + part.Position);

    private static ComponentInstance R(string name, int x, int y, Orientation orientation = default) =>
        new(ObjectId.NewId(), Resistor, name, new GridPoint(x, y)) { Orientation = orientation };

    private static Wire W(int ax, int ay, int bx, int by) => new(ObjectId.NewId(), new GridPoint(ax, ay), new GridPoint(bx, by));

    private static GridSegment S(int ax, int ay, int bx, int by) => new(new GridPoint(ax, ay), new GridPoint(bx, by));

    private static Sheet SheetWith(params SheetObject[] items) => new Sheet(ObjectId.NewId(), "Main").With(items);

    private static ConnectivityResult Nets(Sheet sheet) =>
        new NetExtractor(new Resolver()).Extract(SchematicDocument.Empty.AddSheet(new Sheet(sheet.Id, sheet.Name)).ReplaceSheet(sheet));

    private static IReadOnlyList<GridSegment>? Route(Sheet sheet, GridPoint from, GridPoint to) => WireRouter.Route(sheet, from, to, new Resolver(), Body);

    [Fact]
    public void Pins_in_line_get_one_straight_wire()
    {
        var sheet = SheetWith(R("R1", 0, 0), R("R2", 0, 128));

        Assert.Equal([S(0, 64, 0, 128)], Route(sheet, new GridPoint(0, 64), new GridPoint(0, 128))!);
    }

    [Fact]
    public void Joined_points_need_no_wire()
    {
        var sheet = SheetWith(W(0, 0, 64, 0), W(64, 0, 64, 64));

        Assert.Empty(Route(sheet, new GridPoint(0, 0), new GridPoint(64, 64))!);
    }

    [Fact]
    public void A_wire_goes_around_a_part_in_the_way()
    {
        var between = R("R3", 96, 0);
        var sheet = SheetWith(R("R1", 0, 32), R("R2", 192, 32), between);

        var path = Route(sheet, new GridPoint(0, 32), new GridPoint(192, 32))!;

        var body = Body(between)!.Value;
        Assert.DoesNotContain(path, s => s.IsHorizontal && s.A.Y > body.Min.Y && s.A.Y < body.Max.Y && s.Bounds.Min.X < body.Max.X && s.Bounds.Max.X > body.Min.X);
        Assert.True(path.Count > 1);
    }

    [Fact]
    public void It_ends_on_the_nearest_wire_of_the_net()
    {
        var sheet = SheetWith(R("R1", 0, 0), W(0, 0, 320, 0), R("R2", 160, 96));

        Assert.Equal([S(160, 0, 160, 96)], Route(sheet, new GridPoint(0, 0), new GridPoint(160, 96))!);
    }

    [Fact]
    public void Another_net_in_the_way_is_crossed_and_not_joined()
    {
        var wall = W(-2000, 160, 2000, 160);
        var sheet = SheetWith(R("R1", 0, 0), R("R2", 64, 256), wall);

        var after = PlaceWires.Plan(sheet, Route(sheet, new GridPoint(0, 64), new GridPoint(64, 256))!).ApplyTo(sheet);

        var net = Assert.Single(Nets(after).Nets, n => n.Pins.Length == 2);
        Assert.DoesNotContain(wall.Id, net.Objects);
    }

    [Fact]
    public void There_is_no_way_out_of_a_pin_closed_in_by_others()
    {
        // The pin at the origin has other pins on all four sides.
        var sheet = SheetWith(R("R1", 0, 0), R("R2", 16, 0), R("R3", -16, 0), R("R4", 0, -80), R("R5", 0, 16), R("R6", 320, 0));

        Assert.Null(Route(sheet, new GridPoint(0, 0), new GridPoint(320, 0)));
    }

    /// <summary>The promise that matters: whatever is on the sheet, exactly the two nets asked for are joined.</summary>
    [Fact]
    public void Random_circuits_are_wired_without_joining_anything_else()
    {
        var random = new Random(20261229);
        var routed = 0;
        for (var circuit = 0; circuit < 60; circuit++)
        {
            var parts = Enumerable.Range(1, 12)
                .Select(i => R($"R{i}", random.Next(0, 40) * 16, random.Next(0, 40) * 16, Orientation.All[random.Next(8)]))
                .ToArray();
            var sheet = SheetWith(parts);
            for (var wire = 0; wire < 10; wire++)
            {
                var (a, b) = (parts[random.Next(parts.Length)], parts[random.Next(parts.Length)]);
                var (pinA, pinB) = (random.Next(2), random.Next(2));
                var before = Nets(sheet);
                var (from, to) = (before.NetOf(a.Id, pinA)!, before.NetOf(b.Id, pinB)!);
                if (Route(sheet, At(a, pinA), At(b, pinB)) is not { Count: > 0 } path)
                {
                    continue;
                }

                Assert.All(path, s => Assert.True(s.IsHorizontal || s.IsVertical));
                sheet = PlaceWires.Plan(sheet, path).ApplyTo(sheet);
                var expected = before.Nets.Where(n => n != from && n != to).Select(n => n.Pins.ToHashSet()).Append([.. from.Pins, .. to.Pins]);
                var actual = Nets(sheet).Nets.Where(n => n.Pins.Length > 0).Select(n => n.Pins.ToHashSet()).ToList();
                Assert.All(expected.Where(e => e.Count > 0), e => Assert.Contains(actual, e.SetEquals));
                routed++;
            }
        }

        Assert.True(routed > 400, $"only {routed} wires were routed");

        static GridPoint At(ComponentInstance part, int pin) => part.Position + part.Orientation.Apply(new GridPoint(0, 64 * pin));
    }
}
