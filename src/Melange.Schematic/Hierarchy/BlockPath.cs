using System.Collections.Immutable;
using Melange.Core;

namespace Melange.Schematic.Hierarchy;

/// <summary>
/// The blocks one goes through, from a top-level sheet down, to reach one instance of a sheet. A sheet used twice is
/// one sheet with two paths. Two paths are equal when they go through the same blocks.
/// </summary>
public sealed class BlockPath : IEquatable<BlockPath>
{
    private BlockPath(ImmutableArray<ObjectId> blocks)
    {
        Blocks = blocks;
    }

    /// <summary>The top level: no block at all.</summary>
    public static BlockPath Root { get; } = new([]);

    /// <summary>The ids of the block components, outermost first.</summary>
    public ImmutableArray<ObjectId> Blocks { get; }

    public bool IsRoot => Blocks.IsEmpty;

    /// <summary>The path of the sheet the innermost block is on; the root for the root itself.</summary>
    public BlockPath Parent => Blocks.Length <= 1 ? Root : new(Blocks.RemoveAt(Blocks.Length - 1));

    /// <summary>The path into <paramref name="block"/>, a component on the sheet this path leads to.</summary>
    public BlockPath Enter(ObjectId block) => new(Blocks.Add(block));

    public bool Equals(BlockPath? other) => other is not null && Blocks.AsSpan().SequenceEqual(other.Blocks.AsSpan());

    public override bool Equals(object? obj) => Equals(obj as BlockPath);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var block in Blocks)
        {
            hash.Add(block);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => string.Join('/', Blocks);
}
