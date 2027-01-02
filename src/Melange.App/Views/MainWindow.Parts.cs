using Melange.App.ViewModels;
using Melange.App.Workbench;
using Melange.Schematic;

namespace Melange.App.Views;

/// <summary>Parts that are made or changed in the part editor.</summary>
public sealed partial class MainWindow
{
    public PartEditorViewModel PartEditor { get; }

    private void InitializePartEditor()
    {
        PartEditor.ConfirmDiscard = async () => await ChoiceDialog.AskAsync(
            this, "Melange", "Close the part without saving it?", "What you changed in the part editor is lost.", "Discard changes", "Keep editing").ConfigureAwait(true) == 0;
        PartEditor.IsTrusted = model => _verilogA.Trust.Contains(model.Hash);
        PartEditor.Trust = model => _verilogA.Trust.Add([model.Hash]);
        PartEditor.Agree = model => AskAboutModelsAsync([model], "Allow and compile");
        PartEditor.Compile = (model, token) => _verilogA.Compiler.CompileAsync(model, cancellationToken: token);
        PartEditor.AgreeToCode = async files => Editor.Session.Folder is { } folder
            && await _code.AgreedAsync(folder, files, async (names, _) => await AskAboutCodeAsync(names, "Allow and compile").ConfigureAwait(true)).ConfigureAwait(true);
        PartEditor.TrustCode = () => _code.Trust(Editor.Session.Folder!);
        PartEditor.CompileCode = (block, token) => Task.Run(() => _code.Compiler.CompileAsync(block, cancellationToken: token), token);
        PartEditor.SaveProject = SaveProjectAsync;
        PartEditor.OpenFile = OpenWithSystemAsync;
        Editor.PinsMoved += (_, moved) => ViewModel?.Notifications.Warning(
            moved.Count == 1 ? $"{moved[0].Component.Designator} has other pins now" : $"{moved.Count} code blocks have other pins now",
            $"Their source changed. Look at the wires at {string.Join("; ", moved.Take(MostNames).Select(m => $"{string.Join(", ", m.Pins)} of {m.Component.Designator}"))}{(moved.Count > MostNames ? "; and more" : "")}, which were connected.");

        // The sources are edited with other programs, so they are read again when the user comes back.
        Activated += (_, _) => Editor.Session.RereadCode();
        PartEditor.Saved += (_, part) =>
        {
            Workbench.Show(WorkbenchIds.Library);
            LibraryPane.Show(part);
        };
        LibraryPane.EditPart = EditPart;
        LibraryPane.ConfirmRemove = async (question, detail, answer) => await ChoiceDialog.AskAsync(this, "Melange", question, detail, answer, "Cancel").ConfigureAwait(true) == 0;
        Inspector.ModelEditor = LibraryPane.Models;
        Inspector.EditPart = EditPart;
    }

    /// <summary>Asks whether the code of a project may run.</summary>
    private async Task<bool> AskAboutCodeAsync(IReadOnlyList<string> files, string yes) =>
        await ChoiceDialog.AskAsync(
            this,
            "Melange",
            "Allow the code of this project?",
            $"This project has code blocks ({string.Join(", ", files.Take(MostNames))}{(files.Count > MostNames ? " and more" : "")}). "
                + "To simulate, Melange compiles their source and ngspice runs the result, which can do anything a program on this computer can. Allow it only if you trust where the project comes from. Melange does not ask again for this project folder.",
            yes,
            "Cancel").ConfigureAwait(true) == 0;

    private void EditPart(ComponentRef reference)
    {
        if (PartEditor.Edit(reference) is { } why)
        {
            ViewModel?.Notifications.Info($"{reference.Name[(reference.Name.LastIndexOf('/') + 1)..]} can't be edited", why);
        }
    }
}
