using Melange.Core;
using Melange.Core.Geometry;

namespace Melange.Controls.Schematic;

/// <summary>
/// Which parts lie on which, so that each is drawn as a whole: a part's text and pin marks are drawn before the
/// bodies of the parts on top of it. Parts that overlap no other share the bottom layer, so a normal sheet
/// is still drawn in one pass.
/// </summary>
internal sealed class PartStack
{
    private readonly Dictionary<ObjectId, (int Layer, bool Covered)> _stacked = [];

    public static PartStack Empty { get; } = new();

    /// <summary>The part's layer, 0 at the bottom, and whether a part on a higher layer overlaps it.</summary>
    public (int Layer, bool Covered) this[ObjectId id] => _stacked.GetValueOrDefault(id);

    /// <param name="parts">The bounds of the parts in drawing order, bottom first.</param>
    public static PartStack Compute(IReadOnlyList<(ObjectId Id, GridRect Bounds)> parts)
    {
        // Sweep from left to right, comparing each part only with those that reach as far as its left edge.
        var below = new Dictionary<int, List<int>>();
        var open = new List<int>();
        foreach (var i in Enumerable.Range(0, parts.Count).OrderBy(i => parts[i].Bounds.Min.X))
        {
            var bounds = parts[i].Bounds;
            open.RemoveAll(o => parts[o].Bounds.Max.X <= bounds.Min.X);
            foreach (var other in open)
            {
                if (Overlap(parts[other].Bounds, bounds))
                {
                    var upper = Math.Max(i, other);
                    if (!below.TryGetValue(upper, out var lower))
                    {
                        below[upper] = lower = [];
                    }

                    lower.Add(Math.Min(i, other));
                }
            }

            open.Add(i);
        }

        if (below.Count == 0)
        {
            return Empty;
        }

        var stack = new PartStack();
        foreach (var (upper, lower) in below.OrderBy(b => b.Key))
        {
            var layer = 0;
            foreach (var part in lower)
            {
                var id = parts[part].Id;
                var under = stack[id].Layer;
                stack._stacked[id] = (under, true);
                layer = Math.Max(layer, under + 1);
            }

            stack._stacked[parts[upper].Id] = (layer, false);
        }

        return stack;
    }

    // Parts that only touch, such as two joined pin to pin, do not cover each other.
    private static bool Overlap(GridRect a, GridRect b) =>
        a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y;
}
