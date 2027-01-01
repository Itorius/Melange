using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.ViewModels;

/// <summary>
/// The editor for the text of a model of the project, which is shown over the window. The Library pane lists the models with the project's
/// parts, and the Inspector opens the one that a part uses. Each change is one undo step.
/// </summary>
public sealed partial class ProjectModelsViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;
    private ProjectModel? _edited;
    private string _start = "";
    private Func<ProjectModel, SchematicEdit>? _use;

    public ProjectModelsViewModel(SchematicEditorViewModel editor) => _editor = editor ?? throw new ArgumentNullException(nameof(editor));

    /// <summary>Whether the text editor is open.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    /// <summary>Why the text could not be applied; null when nothing is wrong.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

    public bool IsChanged => Text != _start;

    /// <summary>Opens the editor for a new model.</summary>
    /// <param name="text">What to start with.</param>
    /// <param name="use">Has a part use the model, in the same undo step; null for none.</param>
    public void New(string text = "", Func<ProjectModel, SchematicEdit>? use = null) => Open(null, "New model", text, use);

    /// <summary>Opens the editor for a model of the project.</summary>
    public void Open(ProjectModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Open(model, model.IsSubcircuit ? $"Subcircuit {model.Name}" : $"Model {model.Name}", model.Text, null);
    }

    private void Open(ProjectModel? model, string title, string text, Func<ProjectModel, SchematicEdit>? use)
    {
        _edited = model;
        _start = text;
        _use = use;
        Title = title;
        Text = text;
        Problem = null;
        IsOpen = true;
    }

    [RelayCommand]
    private void Cancel() => IsOpen = false;

    [RelayCommand]
    private void Apply()
    {
        var models = ProjectModel.Read(Text ?? "", out var rest);
        if (rest.Length > 0 && _edited is not null && models is [var only])
        {
            // The first model has what else is in the models file, such as a function. That stays, but this is not the place to change it.
            _ = ProjectModel.Read(_edited.Text, out var kept);
            if (rest == kept)
            {
                (models, rest) = ([only with { Text = Text!.ReplaceLineEndings("\n").Trim() }], "");
            }
        }

        if (models.IsEmpty)
        {
            Problem = "Type a .model line, or a .subckt with its .ends.";
        }
        else if (rest.Length > 0)
        {
            Problem = $"This is not part of a model: {rest.Split('\n')[0]}";
        }
        else if (_edited is not null && models.Count > 1)
        {
            Problem = "This is more than one model. Only one can be here.";
        }
        else
        {
            var edits = models.Select(m => new SetModel(_edited, m)).ToImmutableArray<SchematicEdit>();
            var label = edits.Length == 1 ? edits[0].Label : $"Add {edits.Length} models";
            if (_use is { } use)
            {
                edits = edits.Add(use(models[0]));
            }

            _editor.Apply(edits.Length == 1 ? edits[0] : new CompositeEdit(label, edits));
            Problem = _editor.Error;
            IsOpen = Problem is not null;
        }
    }

    partial void OnTextChanged(string value) => Problem = null;
}
