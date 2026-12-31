namespace Melange.Schematic;

/// <summary>
/// The project's own copy of a library part, so that the project does not need the library it came from. Sheets refer to the
/// part as before; the copy counts instead of the library's part.
/// </summary>
/// <param name="Reference">What sheets call the part, such as <c>models:LM358.lib/LM358</c>.</param>
/// <param name="Text">Its definition, symbol and model, as in its file (<c>PartFile</c> in <c>Melange.Library</c>).</param>
public sealed record ProjectPart(ComponentRef Reference, string Text)
{
    public bool Is(ComponentRef reference) => Is(reference.ToString());

    public bool Is(string reference) => string.Equals(Reference.ToString(), reference, StringComparison.OrdinalIgnoreCase);
}
