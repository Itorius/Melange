using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Melange.App.ViewModels;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Application.Autosave;
using Melange.Core.Diagnostics;
using Melange.IO;

namespace Melange.App.Views;

/// <summary>What to do with unsaved changes before the project is replaced or the window closes.</summary>
public enum UnsavedChoice
{
    Save,
    Discard,
    Cancel,
}

/// <summary>Projects: new, open, save, save as, the unsaved-changes question, autosave and crash recovery.</summary>
public sealed partial class MainWindow
{
    private AutosaveStore? _autosave;
    private DispatcherTimer? _autosaveTimer;
    private bool _closeConfirmed;
    private bool _askingToClose;

    /// <summary>Asks what to do with unsaved changes to the named project. Tests replace it.</summary>
    public Func<string, Task<UnsavedChoice>> ConfirmUnsaved { get; set; }

    private async Task<UnsavedChoice> AskUnsavedAsync(string name) =>
        await ChoiceDialog.AskAsync(this, "Melange", $"Save changes to {name}?", "Your changes are lost if you don't save them.", "Save", "Don't save", "Cancel").ConfigureAwait(true) switch
        {
            0 => UnsavedChoice.Save,
            1 => UnsavedChoice.Discard,
            _ => UnsavedChoice.Cancel,
        };

    private async Task<bool> AskRecoverAsync(RecoveryEntry entry) =>
        await ChoiceDialog.AskAsync(
            this,
            "Melange",
            $"Recover unsaved changes to {entry.DisplayName}?",
            $"Melange closed without saving them. They were autosaved at {entry.SavedAt.ToLocalTime():t} on {entry.SavedAt.ToLocalTime():d}. The project file itself was not changed.",
            "Recover",
            "Discard").ConfigureAwait(true) == 0;

    /// <summary>Asks whether to recover an autosaved copy left by a crash. Tests replace it.</summary>
    public Func<RecoveryEntry, Task<bool>> ConfirmRecover { get; set; }

    /// <summary>
    /// Where copies of the changed project go every <see cref="AutosaveStore.Interval"/>; null (the default, and in
    /// tests) keeps none. Setting it starts the timer.
    /// </summary>
    public AutosaveStore? Autosave
    {
        get => _autosave;
        set
        {
            _autosave = value;
            _autosaveTimer?.Stop();
            _autosaveTimer = null;
            if (value is not null)
            {
                _autosaveTimer = new DispatcherTimer { Interval = AutosaveStore.Interval };
                _autosaveTimer.Tick += async (_, _) => await AutosaveAsync().ConfigureAwait(true);
                _autosaveTimer.Start();
            }
        }
    }

    private void InitializeProjects()
    {
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SchematicEditorViewModel.DocumentTitle))
            {
                UpdateDocumentTitle();
            }
        };
        Workbench.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkbenchController.Layout))
            {
                UpdateDocumentTitle();
            }
        };
        DataContextChanged += (_, _) => UpdateDocumentTitle();
        Closing += OnClosingProject;
        UpdateDocumentTitle();
    }

    /// <summary>Starts a new, untitled project, after asking about unsaved changes; false when cancelled.</summary>
    public async Task<bool> NewProjectAsync()
    {
        if (!await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            return false;
        }

        Replace(SchematicEditorViewModel.NewSession());
        return true;
    }

    /// <summary>
    /// Opens a project file, after asking about unsaved changes. Returns null when it opened, an empty string when the
    /// user cancelled, or why it could not be opened (the current project stays open then).
    /// </summary>
    public async Task<string?> OpenProjectAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            return "";
        }

        var (session, diagnostics) = await Task.Run(() => DocumentSession.Open(path)).ConfigureAwait(true);
        if (session is null)
        {
            var why = diagnostics.FirstOrDefault(d => d.IsError)?.Message ?? "the file could not be read.";
            return $"Could not open {Path.GetFileName(path)}: {why}";
        }

        Replace(session);
        ShowSchematic();
        ShowMovedDefinitions(diagnostics);
        return null;
    }

    /// <summary>Says where the parameters and models went that an older project had as text on its sheets, and what its models file has that is no model.</summary>
    private void ShowMovedDefinitions(IReadOnlyList<Diagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Code == ProjectStore.MovedDefinitionsCode)
            {
                ViewModel?.Notifications.Info("Parameters and models are off the schematic", $"{diagnostic.Message} The project file changes when you save.");
            }
            else if (diagnostic.Code == ProjectStore.IgnoredTextCode)
            {
                ViewModel?.Notifications.Warning("Some of the models file is not used", diagnostic.Message);
            }
        }
    }

    /// <summary>
    /// Imports an LTspice schematic as a new, unsaved project, after asking about unsaved changes. What was not carried
    /// over goes to the Problems pane. Answers as <see cref="OpenProjectAsync"/> does.
    /// </summary>
    public async Task<string?> ImportAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!await ConfirmDiscardAsync().ConfigureAwait(true))
        {
            return "";
        }

        DocumentSession session;
        IReadOnlyList<Diagnostic> report;
        try
        {
            (session, report) = await Task.Run(() => ProjectImport.FromLTspice(path, Editor.Library)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not import {Path.GetFileName(path)}: {e.Message}";
        }

        Replace(session);
        Editor.ImportReport = report;
        ShowSchematic();
        var warnings = report.Count(d => d.Severity == DiagnosticSeverity.Warning);
        if (warnings > 0)
        {
            Workbench.Show(WorkbenchIds.Problems);
            ViewModel?.Notifications.Warning($"Imported {Path.GetFileName(path)}", $"{(warnings == 1 ? "1 thing" : $"{warnings} things")} could not be carried over as in LTspice. The Problems pane lists them.");
        }
        else
        {
            var moved = Editor.Models.Count > 0 || session.Schematic.Sheets.Exists(s => s.Parameters.Count > 0)
                ? " Its parameters are in the Inspector when nothing is selected, and its models in the Library pane."
                : "";
            ViewModel?.Notifications.Info($"Imported {Path.GetFileName(path)}", $"Save it to keep it as a Melange project. The LTspice file stays as it is.{moved}");
        }

        return null;
    }

    private void ShowSchematic()
    {
        Workbench.Show(WorkbenchIds.SchematicDocument);
        Dispatcher.UIThread.Post(() => this.GetVisualDescendants().OfType<SchematicEditorView>().FirstOrDefault()?.SchematicCanvas.ZoomToFit(), DispatcherPriority.Loaded);
    }

    /// <summary>Saves the project to its file, asking for one when it has none; false when cancelled or it failed.</summary>
    public async Task<bool> SaveProjectAsync()
    {
        if (Editor.Session.Path is null)
        {
            return await SaveProjectAsAsync().ConfigureAwait(true);
        }

        return SaveProjectAs(Editor.Session.Path);
    }

    /// <summary>Asks for a file and saves the project there; false when cancelled or it failed.</summary>
    public async Task<bool> SaveProjectAsAsync()
    {
        var dialogs = ViewModel?.Dialogs;
        var path = dialogs is null ? null : await dialogs.PickProjectSaveFileAsync(Editor.ProjectName).ConfigureAwait(true);
        return path is not null && SaveProjectAs(path);
    }

    /// <summary>Saves the project to <paramref name="path"/>, which becomes its file; false (with the error shown) when it failed.</summary>
    public bool SaveProjectAs(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!path.EndsWith(ProjectStore.ProjectExtension, StringComparison.OrdinalIgnoreCase))
        {
            path += ProjectStore.ProjectExtension;
        }

        try
        {
            // The user's own code stays that in another folder.
            var isTrusted = Editor.Session.Folder is { } before && !Editor.Session.Schematic.Code.IsEmpty && _code.IsTrusted(before);
            Editor.Session.Save(path);
            if (isTrusted)
            {
                _code.Trust(Editor.Session.Folder!);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ViewModel?.ShowError($"Could not save {Path.GetFileName(path)}: {e.Message}");
            return false;
        }

        Autosave?.Clear(Editor.Session);
        ViewModel?.ShowError(null);
        ViewModel?.AddRecentFile(Editor.Session.Path!);
        return true;
    }

    /// <summary>Saves a copy of the project when it changed since the last one (the timer's work); off the UI thread.</summary>
    public async Task<bool> AutosaveAsync()
    {
        if (Autosave is not { } store)
        {
            return false;
        }

        var session = Editor.Session;
        try
        {
            return await Task.Run(() => store.Save(session)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // An autosave that fails must not get in the way; the next one tries again.
            return false;
        }
    }

    /// <summary>
    /// Offers back the copies a crashed Melange left, newest first: a recovered one becomes the open project, a
    /// declined one is deleted. Returns whether a project was recovered.
    /// </summary>
    public async Task<bool> OfferRecoveryAsync()
    {
        if (Autosave is not { } store)
        {
            return false;
        }

        foreach (var entry in store.Pending())
        {
            if (!await ConfirmRecover(entry).ConfigureAwait(true))
            {
                store.Discard(entry);
                continue;
            }

            var (session, diagnostics) = store.Recover(entry);
            if (session is null)
            {
                ViewModel?.ShowError($"Could not recover {entry.DisplayName}: {diagnostics.FirstOrDefault(d => d.IsError)?.Message}");
                continue;
            }

            Editor.Load(session);
            Workbench.Show(WorkbenchIds.SchematicDocument);
            return true;
        }

        return false;
    }

    /// <summary>Closes the window after asking about unsaved changes (the Exit command).</summary>
    public async Task RequestCloseAsync()
    {
        // A second close, from the taskbar say, while the question is still open.
        if (_askingToClose)
        {
            return;
        }

        _askingToClose = true;
        try
        {
            if (!await ConfirmDiscardAsync().ConfigureAwait(true))
            {
                return;
            }
        }
        finally
        {
            _askingToClose = false;
        }

        _closeConfirmed = true;
        Close();
    }

    /// <summary>True when the project may be replaced: it has no unsaved changes, or the user saved or discarded them.</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!Editor.IsDirty)
        {
            return true;
        }

        return await ConfirmUnsaved(Editor.ProjectName).ConfigureAwait(true) switch
        {
            UnsavedChoice.Save => await SaveProjectAsync().ConfigureAwait(true),
            UnsavedChoice.Discard => true,
            _ => false,
        };
    }

    private void Replace(DocumentSession session)
    {
        Autosave?.Clear(Editor.Session);
        Editor.Load(session);
        Run.ForgetLastRun();
    }

    // Every close asks first, Close() from code too: the close button that Avalonia draws in the title bar on Windows calls
    // Close(), so WindowClosingEventArgs.IsProgrammatic does not tell the user's close from ours.
    private void OnClosingProject(object? sender, WindowClosingEventArgs e)
    {
        if (!_closeConfirmed && Editor.IsDirty)
        {
            e.Cancel = true;
            _ = RequestCloseAsync();
            return;
        }

        _autosaveTimer?.Stop();
        if (_closeConfirmed || !Editor.IsDirty)
        {
            Autosave?.Clear(Editor.Session);
        }
    }

    private void UpdateDocumentTitle()
    {
        if (Workbench?.Find(WorkbenchIds.SchematicDocument) is { } document)
        {
            document.Title = Editor.DocumentTitle;
        }

        if (ViewModel is { } viewModel)
        {
            viewModel.ProjectTitle = Editor.DocumentTitle;
        }
    }
}
