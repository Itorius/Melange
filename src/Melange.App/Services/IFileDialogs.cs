namespace Melange.App.Services;

/// <summary>File pickers, behind an interface so view models can be tested without a window.</summary>
public interface IFileDialogs
{
    /// <summary>Asks for a project or result file to open; null when the user cancels.</summary>
    Task<string?> PickResultFileAsync();

    /// <summary>Asks for an LTspice schematic to import; null when the user cancels.</summary>
    Task<string?> PickImportFileAsync() => Task.FromResult<string?>(null);

    /// <summary>Asks where to save a project, suggesting <paramref name="suggestedName"/>; null when the user cancels.</summary>
    Task<string?> PickProjectSaveFileAsync(string suggestedName) => Task.FromResult<string?>(null);
}
