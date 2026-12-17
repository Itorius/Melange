using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Melange.App.Services;

/// <summary>File pickers through the window's platform storage provider.</summary>
public sealed class StorageFileDialogs(TopLevel owner) : IFileDialogs
{
    private static readonly FilePickerFileType RawFiles = new("Simulation results")
    {
        Patterns = ["*.raw"],
    };

    public async Task<string?> PickResultFileAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open simulation results",
            AllowMultiple = false,
            FileTypeFilter = [RawFiles, FilePickerFileTypes.All],
        }).ConfigureAwait(true);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
