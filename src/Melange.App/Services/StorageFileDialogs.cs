using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Melange.Application;
using Melange.Application.Models;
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

    private static readonly FilePickerFileType LTspiceSchematics = new("LTspice schematics")
    {
        Patterns = ["*" + ProjectImport.LTspiceExtension],
    };

    private static readonly FilePickerFileType ModelFiles = new("SPICE and Verilog-A model files")
    {
        Patterns = [.. ImportedModels.Extensions.Select(e => "*" + e)],
    };

    public Task<string?> PickResultFileAsync() => PickAsync("Open", [Supported, Projects, RawFiles, FilePickerFileTypes.All]);

    public Task<string?> PickImportFileAsync() => PickAsync("Import LTspice schematic", [LTspiceSchematics, FilePickerFileTypes.All]);

    public async Task<IReadOnlyList<string>> PickModelFilesAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import model files",
            AllowMultiple = true,
            FileTypeFilter = [ModelFiles, FilePickerFileTypes.All],
        }).ConfigureAwait(true);
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<string?> PickModelFolderAsync()
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add a folder of models" }).ConfigureAwait(true);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickAsync(string title, IReadOnlyList<FilePickerFileType> types)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = types,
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

    public async Task<string?> PickExportFileAsync(string title, string suggestedName, IReadOnlyList<ExportFileType> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName + types[0].Extension,
            DefaultExtension = types[0].Extension.TrimStart('.'),
            FileTypeChoices = [.. types.Select(t => new FilePickerFileType(t.Name) { Patterns = ["*" + t.Extension] })],
            ShowOverwritePrompt = true,
        }).ConfigureAwait(true);
        return file?.TryGetLocalPath();
    }
}
