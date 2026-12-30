using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.ViewModels;

/// <summary>A model of the project in the Library pane.</summary>
public sealed partial class ProjectModelItem(ProjectModel model, Action<ProjectModel> edit, Action<ProjectModel> delete)
{
    public ProjectModel Model { get; } = model;

    public string Name => Model.Name;

    /// <summary>The type of a <c>.model</c>, such as <c>NPN</c>.</summary>
    public string Kind => Model.IsSubcircuit ? "Subcircuit" : Model.Type;

    public string Text => Model.Text;

    [RelayCommand]
    private void Edit() => edit(Model);

    [RelayCommand]
    private void Delete() => delete(Model);
}

/// <summary>
/// The models the project has of its own (Library pane, Project models), and the editor for their text, which is shown over the
/// window. Each change is one undo step.
/// </summary>
public sealed partial class ProjectModelsViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;
    private ProjectModel? _edited;

    public ProjectModelsViewModel(SchematicEditorViewModel editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SchematicEditorViewModel.Models))
            {
                Refresh();
            }
        };
        Refresh();
    }

    public ObservableCollection<ProjectModelItem> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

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

    public bool IsChanged => Text != (_edited?.Text ?? "");

    /// <summary>Opens the editor for new models.</summary>
    [RelayCommand]
    private void Add() => Open(null);

    public void Open(ProjectModel? model)
    {
        _edited = model;
        Title = model is null ? "New model" : model.IsSubcircuit ? $"Subcircuit {model.Name}" : $"Model {model.Name}";
        Text = model?.Text ?? "";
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
            Problem = "This is more than one model. Add the others with the + button.";
        }
        else
        {
            var edits = models.Select(m => new SetModel(_edited, m)).ToImmutableArray<SchematicEdit>();
            _editor.Apply(edits.Length == 1 ? edits[0] : new CompositeEdit($"Add {edits.Length} models", edits));
            Problem = _editor.Error;
            IsOpen = Problem is not null;
        }
    }

    partial void OnTextChanged(string value) => Problem = null;

    private void Refresh()
    {
        Items.Clear();
        foreach (var model in _editor.Models.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            Items.Add(new ProjectModelItem(model, Open, m => _editor.Apply(new SetModel(m, null))));
        }

        OnPropertyChanged(nameof(IsEmpty));
    }
}
