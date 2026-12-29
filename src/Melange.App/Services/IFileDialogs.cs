namespace Melange.App.Services;

/// <summary>A kind of file that can be exported: its name for the user, and its extension with the dot.</summary>
public sealed record ExportFileType(string Name, string Extension);

/// <summary>File pickers, behind an interface so view models can be tested without a window.</summary>
public interface IFileDialogs
{
    /// <summary>Asks for a project or result file to open; null when the user cancels.</summary>
    Task<string?> PickResultFileAsync();

    /// <summary>Asks for an LTspice schematic to import; null when the user cancels.</summary>
    Task<string?> PickImportFileAsync() => Task.FromResult<string?>(null);

    /// <summary>Asks for SPICE model files to import; empty when the user cancels.</summary>
    Task<IReadOnlyList<string>> PickModelFilesAsync() => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Asks for a folder of SPICE model files; null when the user cancels.</summary>
    Task<string?> PickModelFolderAsync() => Task.FromResult<string?>(null);

    /// <summary>Asks where to save a project, suggesting <paramref name="suggestedName"/>; null when the user cancels.</summary>
    Task<string?> PickProjectSaveFileAsync(string suggestedName) => Task.FromResult<string?>(null);

    /// <summary>
    /// Asks where to export to, as one of <paramref name="types"/>; the first is suggested. The extension of the answer says
    /// which was chosen. Null when the user cancels.
    /// </summary>
    Task<string?> PickExportFileAsync(string title, string suggestedName, IReadOnlyList<ExportFileType> types) => Task.FromResult<string?>(null);
}
