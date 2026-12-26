using Melange.Core.Diagnostics;
using Melange.Formats.LTspice.Schematics;
using Melange.IO.Import;
using Melange.Library;

namespace Melange.Application;

/// <summary>Opens files of other programs as new projects. The files are only read.</summary>
public static class ProjectImport
{
    public const string LTspiceExtension = ".asc";

    /// <summary>
    /// An LTspice schematic as a new, unsaved project named after the file, and the report of what was left out or
    /// changed. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file cannot be read.
    /// </summary>
    /// <param name="file">The <c>.asc</c> file.</param>
    /// <param name="catalog">Should have the LTspice library, which the parts refer to.</param>
    public static (DocumentSession Session, IReadOnlyList<Diagnostic> Report) FromLTspice(string file, IComponentCatalog catalog)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        ArgumentNullException.ThrowIfNull(catalog);
        var name = Path.GetFileNameWithoutExtension(file);
        var result = AscImporter.Import(AscReader.Read(File.ReadAllBytes(file)), string.IsNullOrWhiteSpace(name) ? "Imported" : name, catalog, file);
        return (DocumentSession.NewUnsaved(result.Project), result.Report);
    }
}
