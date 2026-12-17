using System.Numerics;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic.Editing;

namespace Melange.Schematic.Spatial;

/// <summary>
/// Finds the objects of one sheet by position, for hit testing, box selection and culling.
/// Objects are kept in square grid buckets; <see cref="Update"/> applies only what
/// <see cref="SchematicDiff"/> reports changed, so keeping the index in step with each new
/// snapshot costs time in proportion to the edit, not the sheet. Not thread-safe.
/// </summary>
public sealed class SpatialIndex
{
    /// <summary>The default bucket size: 16 snap steps.</summary>
    public const int DefaultCellSize = 256;

    // Objects covering more cells than this go in a list that every query checks, so one huge
    // wire does not fill thousands of buckets.
    private const int MaxCellsPerObject = 1024;

    private readonly IObjectGeometry _geometry;
    private readonly int _shift;
    private readonly Dictionary<ObjectId, Entry> _entries = [];
    private readonly Dictionary<(int X, int Y), List<ObjectId>> _buckets = [];
    private readonly HashSet<ObjectId> _oversized = [];

    public SpatialIndex(Sheet sheet, IObjectGeometry geometry, int cellSize = DefaultCellSize)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(geometry);
        if (cellSize < 1 || !BitOperations.IsPow2(cellSize))
        {
            throw new ArgumentOutOfRangeException(nameof(cellSize), cellSize, "The cell size must be a power of two.");
        }

        _geometry = geometry;
        _shift = BitOperations.Log2((uint)cellSize);
        Sheet = sheet;
        Rebuild();
    }

    /// <summary>The sheet the index currently describes.</summary>
    public Sheet Sheet { get; private set; }

    public int Count => _entries.Count;

    /// <summary>Brings the index in step with a new version of the sheet; a different sheet is indexed from scratch.</summary>
    public void Update(Sheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (sheet.Id != Sheet.Id)
        {
            Sheet = sheet;
            Rebuild();
            return;
        }

        var changes = SchematicDiff.Compute(Sheet, sheet);
        Sheet = sheet;
        foreach (var change in changes)
        {
            Remove(change.ObjectId);
            if (change.Kind != ChangeKind.Removed)
            {
                Add(sheet.Objects[change.ObjectId]);
            }
        }
    }

    /// <summary>Indexes every object again, for example after symbols were loaded and component shapes changed.</summary>
    public void Rebuild()
    {
        _entries.Clear();
        _buckets.Clear();
        _oversized.Clear();
        foreach (var item in Sheet.Objects.Values)
        {
            Add(item);
        }
    }

    public ObjectShape? ShapeOf(ObjectId id) => _entries.TryGetValue(id, out var entry) ? entry.Shape : null;

    /// <summary>
    /// The objects within <paramref name="tolerance"/> of <paramref name="point"/>, topmost first:
    /// annotations before components before wires, and within a layer the newest first.
    /// </summary>
    public IReadOnlyList<ObjectId> HitTest(GridPoint point, int tolerance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        var area = new GridRect(point, point).Inflate(tolerance);
        return Candidates(area)
            .Where(id => _entries[id].Shape.Hits(point, tolerance))
            .OrderByDescending(id => _entries[id].Shape.Layer)
            .ThenByDescending(id => id)
            .ToList();
    }

    /// <summary>The objects whose bounds lie entirely inside <paramref name="rect"/> (a left-to-right box selection), by id.</summary>
    public IReadOnlyList<ObjectId> Inside(GridRect rect) =>
        Candidates(rect).Where(id => rect.Contains(_entries[id].Shape.Bounds)).Order().ToList();

    /// <summary>The objects that share a point with <paramref name="rect"/> (a right-to-left box selection), by id.</summary>
    public IReadOnlyList<ObjectId> Touching(GridRect rect) =>
        Candidates(rect).Where(id => _entries[id].Shape.Touches(rect)).Order().ToList();

    /// <summary>The objects whose bounds meet <paramref name="viewport"/>, in drawing order (bottom layer first, oldest first).</summary>
    public IReadOnlyList<ObjectId> Visible(GridRect viewport) =>
        Candidates(viewport)
            .Where(id => _entries[id].Shape.Bounds.Intersects(viewport))
            .OrderBy(id => _entries[id].Shape.Layer)
            .ThenBy(id => id)
            .ToList();

    private HashSet<ObjectId> Candidates(GridRect area)
    {
        var (minX, minY, maxX, maxY) = Cells(area);
        var result = new HashSet<ObjectId>(_oversized);
        var cells = ((long)maxX - minX + 1) * ((long)maxY - minY + 1);
        if (cells > _buckets.Count)
        {
            // A huge area (zoomed far out): walking the buckets is cheaper than walking the cells.
            foreach (var (key, ids) in _buckets)
            {
                if (key.X >= minX && key.X <= maxX && key.Y >= minY && key.Y <= maxY)
                {
                    result.UnionWith(ids);
                }
            }

            return result;
        }

        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                if (_buckets.TryGetValue((x, y), out var ids))
                {
                    result.UnionWith(ids);
                }
            }
        }

        return result;
    }

    private void Add(SheetObject item)
    {
        var shape = _geometry.ShapeOf(item);
        var cells = Cells(shape.Bounds);
        var (minX, minY, maxX, maxY) = cells;
        var oversized = ((long)maxX - minX + 1) * ((long)maxY - minY + 1) > MaxCellsPerObject;
        _entries[item.Id] = new Entry(shape, cells, oversized);
        if (oversized)
        {
            _oversized.Add(item.Id);
            return;
        }

        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                if (!_buckets.TryGetValue((x, y), out var ids))
                {
                    _buckets[(x, y)] = ids = [];
                }

                ids.Add(item.Id);
            }
        }
    }

    private void Remove(ObjectId id)
    {
        if (!_entries.Remove(id, out var entry))
        {
            return;
        }

        if (entry.Oversized)
        {
            _oversized.Remove(id);
            return;
        }

        var (minX, minY, maxX, maxY) = entry.Cells;
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var ids = _buckets[(x, y)];
                ids.Remove(id);
                if (ids.Count == 0)
                {
                    _buckets.Remove((x, y));
                }
            }
        }
    }

    // Arithmetic shift rounds towards negative infinity, so negative coordinates land in the right cell.
    private (int MinX, int MinY, int MaxX, int MaxY) Cells(GridRect rect) =>
        (rect.Min.X >> _shift, rect.Min.Y >> _shift, rect.Max.X >> _shift, rect.Max.Y >> _shift);

    private readonly record struct Entry(ObjectShape Shape, (int MinX, int MinY, int MaxX, int MaxY) Cells, bool Oversized);
}
