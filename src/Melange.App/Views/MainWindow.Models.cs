using Melange.App.ViewModels;
using Melange.App.Workbench;
using Melange.Application.Models;
using Melange.Library.Sources;
using Melange.Library.VerilogA;

namespace Melange.App.Views;

/// <summary>SPICE model files of manufacturers: the files and folders listed in the settings, whose parts are in the library.</summary>
public sealed partial class MainWindow
{
    private ImportedModels? _models;

    /// <summary>Reads the model files and folders of the settings, and has their parts in the library. Of calls that overlap, the last one counts.</summary>
    public async Task UseModelsAsync()
    {
        IReadOnlyList<string> paths = [.. _settings?.Current.ModelLibraries ?? []];
        _models?.Stop();
        var models = _models = new ImportedModels(paths);
        SettingsPage.Models.Show(paths, null);
        await AddLibraryAsync(models).ConfigureAwait(true);
        if (models == _models)
        {
            SettingsPage.Models.Show(paths, models.Reports);
        }
    }

    /// <summary>Asks whether models that came with the project may run. Their source is in the project, but nobody reads all of it.</summary>
    private async Task<bool> AskAboutModelsAsync(IReadOnlyList<VerilogAModel> models, string yes) =>
        await ChoiceDialog.AskAsync(
            this,
            "Melange",
            models is [var one] ? $"Allow the Verilog-A model {one.Module}?" : $"Allow {models.Count} Verilog-A models?",
            $"This project brings {(models.Count == 1 ? "a model" : "models")} along ({string.Join(", ", models.Take(MostNames).Select(m => $"{m.Module} in {m.Files[0].Name}"))}{(models.Count > MostNames ? " and more" : "")}). "
                + "To simulate, Melange compiles the source and ngspice loads the result as native code, which can do anything a program on this computer can. Allow it only if you trust where the project comes from. Melange asks again when a model changes.",
            yes,
            "Cancel").ConfigureAwait(true) == 0;

    private const int MostNames = 5;

    private async Task PickModelsAsync()
    {
        if (ViewModel?.Dialogs is { } dialogs && await dialogs.PickModelFilesAsync().ConfigureAwait(true) is { Count: > 0 } files)
        {
            await ImportModelsAsync(files).ConfigureAwait(true);
        }
    }

    private async Task PickModelFolderAsync()
    {
        if (ViewModel?.Dialogs is { } dialogs && await dialogs.PickModelFolderAsync().ConfigureAwait(true) is { } folder)
        {
            await ImportModelsAsync([folder]).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Adds model files and folders to the settings, and shows the first part of a file in the Library pane, ready to place.
    /// Says what was left out; what has no parts is not added.
    /// </summary>
    public async Task ImportModelsAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (_settings is not { } settings)
        {
            return;
        }

        var added = new List<(string Path, ModelFileCheck? Check, bool IsNew)>();
        foreach (var path in paths.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))))
        {
            ModelFileCheck? check = null;
            if (!Directory.Exists(path))
            {
                try
                {
                    check = await Task.Run(() => ImportedModels.Check(path)).ConfigureAwait(true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ViewModel?.Notifications.Error($"Could not import {Path.GetFileName(path)}", e.Message);
                    continue;
                }

                if (check.Parts.Count == 0)
                {
                    ViewModel?.Notifications.Error($"No parts in {Path.GetFileName(path)}", string.Join(" ", check.Problems));
                    continue;
                }
            }

            var isNew = false;
            settings.Update(s => isNew = s.AddModelLibrary(path));
            added.Add((path, check, isNew));
        }

        if (added.Count == 0)
        {
            return;
        }

        await UseModelsAsync().ConfigureAwait(true);
        var models = _models!;
        PartInfo? first = null;
        foreach (var (path, check, isNew) in added)
        {
            var name = Path.GetFileName(path);
            if (check is null)
            {
                var report = models.Reports.FirstOrDefault(r => r.Path == path);
                if (report is { Parts: 0 } && isNew)
                {
                    ViewModel?.Notifications.Error($"No parts in {name}", "The folder has no model files that Melange can use.");
                    await RemoveModelsAsync(path).ConfigureAwait(true);
                }
                else if (report is not null)
                {
                    ViewModel?.Notifications.Success($"Added {name}: {ModelLibraryRow.Count(report)}", "Find them in the Library pane under Imported models.");
                }
                else
                {
                    ViewModel?.Notifications.Info($"{name} is in the list already", "It is in a folder of your model libraries.");
                }

                continue;
            }

            var parts = models.PartsOf(path);
            if (parts.Count == 0)
            {
                ViewModel?.Notifications.Warning($"{name} is not used", $"Another file called {name} is in your model libraries, and its parts have the same names. Rename one of the two files.");
                if (isNew)
                {
                    await RemoveModelsAsync(path).ConfigureAwait(true);
                }

                continue;
            }

            first ??= parts[0];
            var title = $"Imported {name}: {(parts.Count == 1 ? "1 part" : $"{parts.Count} parts")}";
            if (check.Problems.Count > 0)
            {
                ViewModel?.Notifications.Warning(title, string.Join(" ", check.Problems));
            }
            else
            {
                ViewModel?.Notifications.Success(title, "Find them in the Library pane under Imported models.");
            }
        }

        if (first is not null)
        {
            Workbench.Show(WorkbenchIds.Library);
            LibraryPane.Show(first);
        }
    }

    /// <summary>Takes a file or folder off the list; it stays on the disk.</summary>
    private Task RemoveModelsAsync(string path)
    {
        _settings?.Update(s => s.RemoveModelLibrary(path));
        return UseModelsAsync();
    }
}
