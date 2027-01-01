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

    private void EditPart(ComponentRef reference)
    {
        if (PartEditor.Edit(reference) is { } why)
        {
            ViewModel?.Notifications.Info($"{reference.Name[(reference.Name.LastIndexOf('/') + 1)..]} can't be edited", why);
        }
    }
}
