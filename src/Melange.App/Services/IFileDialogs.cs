namespace Melange.App.Services;

/// <summary>File pickers, behind an interface so view models can be tested without a window.</summary>
public interface IFileDialogs
{
    /// <summary>Asks for a result file to open; null when the user cancels.</summary>
    Task<string?> PickResultFileAsync();
}
