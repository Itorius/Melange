using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Melange.IO;

namespace Melange.App.Services;

/// <summary>File pickers through the window's platform storage provider.</summary>
public sealed class StorageFileDialogs(TopLevel owner) : IFileDialogs
{
    private static readonly FilePickerFileType Supported = new("Projects and results")
    {
        Patterns = ["*" + ProjectStore.ProjectExtension, "*.raw"],
    };

    private static readonly FilePickerFileType Projects = new("Melange projects")
    {
        Patterns = ["*" + ProjectStore.ProjectExtension],
    };

    private static readonly FilePickerFileType RawFiles = new("Simulation results")
    {
        Patterns = ["*.raw"],
    };

    public async Task<string?> PickResultFileAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open",
            AllowMultiple = false,
            FileTypeFilter = [Supported, Projects, RawFiles, FilePickerFileTypes.All],
        }).ConfigureAwait(true);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickProjectSaveFileAsync(string suggestedName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save project",
            SuggestedFileName = suggestedName + ProjectStore.ProjectExtension,
            DefaultExtension = ProjectStore.ProjectExtension.TrimStart('.'),
            FileTypeChoices = [Projects],
            ShowOverwritePrompt = true,
        }).ConfigureAwait(true);
        return file?.TryGetLocalPath();
    }
}
