using Melange.App.Workbench;
using Melange.Application.Models;
using Melange.Library.Sources;

namespace Melange.App.Views;

/// <summary>SPICE model files of manufacturers: importing them as parts, and removing them.</summary>
public sealed partial class MainWindow
{
    private ImportedModels? _models;

    /// <summary>Asks whether imported files may be replaced by others with their names. Tests replace it.</summary>
    public Func<IReadOnlyList<string>, Task<bool>> ConfirmReplaceModels { get; set; }

    /// <summary>Asks whether to remove an imported file. Tests replace it.</summary>
    public Func<string, Task<bool>> ConfirmRemoveModels { get; set; }

    private async Task<bool> AskReplaceModelsAsync(IReadOnlyList<string> files) =>
        await ChoiceDialog.AskAsync(
            this,
            "Melange",
            files.Count == 1 ? $"Replace {files[0]}?" : $"Replace {files.Count} model files?",
            $"You imported other files with these names before: {string.Join(", ", files)}. Schematics that use their parts will use the new ones.",
            "Replace",
            "Cancel").ConfigureAwait(true) == 0;

    private async Task<bool> AskRemoveModelsAsync(string file) =>
        await ChoiceDialog.AskAsync(
            this,
            "Melange",
            $"Remove {file}?",
            "All parts from this file leave the library, and schematics that use them cannot be simulated until you import it again. The file you imported it from stays.",
            "Remove",
            "Cancel").ConfigureAwait(true) == 0;

    /// <summary>Adds the parts of imported model files to the library, and lets the user import more.</summary>
    public Task UseModelsAsync(ImportedModels models)
    {
        _models = models ?? throw new ArgumentNullException(nameof(models));
        return AddLibraryAsync(models);
    }

    private async Task PickModelsAsync()
    {
        if (ViewModel?.Dialogs is { } dialogs && await dialogs.PickModelFilesAsync().ConfigureAwait(true) is { Count: > 0 } files)
        {
            await ImportModelsAsync(files).ConfigureAwait(true);
        }
    }

    /// <summary>Imports model files and shows the first new part in the Library pane, ready to place; says what was left out.</summary>
    public async Task ImportModelsAsync(IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (_models is not { } models)
        {
            return;
        }

        PartInfo? first = null;
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            try
            {
                var import = await Task.Run(() => models.Prepare(file)).ConfigureAwait(true);
                var problems = string.Join(" ", import.Problems);
                if (!import.CanImport)
                {
                    ViewModel?.Notifications.Error($"No parts in {name}", problems);
                    continue;
                }

                if (import.Conflicts.Count > 0 && !await ConfirmReplaceModels(import.Conflicts).ConfigureAwait(true))
                {
                    continue;
                }

                await Task.Run(() => models.Import(import)).ConfigureAwait(true);
                first ??= import.Parts[0];
                var title = $"Imported {name}: {(import.Parts.Count == 1 ? "1 part" : $"{import.Parts.Count} parts")}";
                if (problems.Length > 0)
                {
                    ViewModel?.Notifications.Warning(title, problems);
                }
                else
                {
                    ViewModel?.Notifications.Success(title, "Find them in the Library pane under Imported models.");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ViewModel?.Notifications.Error($"Could not import {name}", e.Message);
            }
        }

        if (first is not null)
        {
            await AddLibraryAsync(models).ConfigureAwait(true);
            Workbench.Show(WorkbenchIds.Library);
            LibraryPane.Show(first);
        }
    }

    /// <summary>Removes the imported file a part comes from, after asking.</summary>
    private async Task RemoveModelsAsync(PartInfo part)
    {
        var file = ImportedModels.FileOf(part);
        if (_models is not { } models || !await ConfirmRemoveModels(file).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            models.Remove(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ViewModel?.Notifications.Error($"Could not remove {file}", e.Message);
            return;
        }

        await AddLibraryAsync(models).ConfigureAwait(true);
    }
}
