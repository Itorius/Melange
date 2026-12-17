namespace Melange.Schematic.Editing;

/// <summary>
/// The current snapshot of a document plus undo and redo stacks of snapshots. Not
/// thread-safe: one owner (the UI thread or a document session) applies all edits.
/// </summary>
public sealed class EditHistory<TDocument>
    where TDocument : class
{
    private readonly List<Entry> _undo = [];
    private readonly List<Entry> _redo = [];

    public EditHistory(TDocument initial, int capacity = 1000)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Current = initial;
        Capacity = capacity;
    }

    /// <summary>Raised after every change of <see cref="Current"/>, with the old and new snapshots.</summary>
    public event EventHandler<SnapshotChangedEventArgs<TDocument>>? Changed;

    public TDocument Current { get; private set; }

    /// <summary>The most undo steps kept; older ones are dropped.</summary>
    public int Capacity { get; }

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public string? UndoLabel => CanUndo ? _undo[^1].Edit.Label : null;

    public string? RedoLabel => CanRedo ? _redo[^1].Edit.Label : null;

    /// <summary>
    /// Applies <paramref name="edit"/>. With <paramref name="mergeWithPrevious"/>, it joins the
    /// previous undo step when the two edits can merge (see <see cref="IEdit{TDocument}.TryMerge"/>).
    /// If the edit throws, nothing changes. An edit that changes nothing adds no undo step.
    /// </summary>
    public TDocument Execute(IEdit<TDocument> edit, bool mergeWithPrevious = false)
    {
        ArgumentNullException.ThrowIfNull(edit);

        var before = Current;
        var after = edit.Apply(before);
        if (ReferenceEquals(after, before) || Equals(after, before))
        {
            return Current;
        }

        if (mergeWithPrevious && CanUndo && _undo[^1].Edit.TryMerge(edit, out var merged))
        {
            var previous = _undo[^1];
            if (ReferenceEquals(after, previous.Before) || Equals(after, previous.Before))
            {
                // The merged step undoes itself (dragged back to the start): drop it.
                _undo.RemoveAt(_undo.Count - 1);
                _redo.Clear();
                SetCurrent(previous.Before);
                return Current;
            }

            _undo[^1] = previous with { Edit = merged, After = after };
        }
        else
        {
            _undo.Add(new Entry(before, edit, after));
            if (_undo.Count > Capacity)
            {
                _undo.RemoveAt(0);
            }
        }

        _redo.Clear();
        SetCurrent(after);
        return after;
    }

    public bool Undo()
    {
        if (!CanUndo)
        {
            return false;
        }

        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(entry);
        SetCurrent(entry.Before);
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo)
        {
            return false;
        }

        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(entry);
        SetCurrent(entry.After);
        return true;
    }

    /// <summary>Replaces the document without an undo step and forgets all history (for example after loading).</summary>
    public void Reset(TDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _undo.Clear();
        _redo.Clear();
        SetCurrent(document);
    }

    private void SetCurrent(TDocument document)
    {
        var old = Current;
        Current = document;
        Changed?.Invoke(this, new SnapshotChangedEventArgs<TDocument>(old, document));
    }

    private sealed record Entry(TDocument Before, IEdit<TDocument> Edit, TDocument After);
}

public sealed class SnapshotChangedEventArgs<TDocument>(TDocument oldSnapshot, TDocument newSnapshot) : EventArgs
{
    public TDocument OldSnapshot { get; } = oldSnapshot;

    public TDocument NewSnapshot { get; } = newSnapshot;
}
