using System.Diagnostics.CodeAnalysis;

namespace Melange.Schematic.Editing;

/// <summary>
/// A small, named change to a document snapshot. Applying it returns a new snapshot, or
/// throws <see cref="EditException"/> and leaves nothing changed.
/// </summary>
public interface IEdit<TDocument>
{
    /// <summary>What the user sees in the undo menu, such as "Move 3 items".</summary>
    string Label { get; }

    TDocument Apply(TDocument document);

    /// <summary>
    /// Combines this edit with <paramref name="next"/> into one undo step (a drag made of many
    /// moves, typing into a property) when the two are of the same kind on the same objects.
    /// </summary>
    bool TryMerge(IEdit<TDocument> next, [NotNullWhen(true)] out IEdit<TDocument>? merged);
}
