using System.Collections.Immutable;
using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Library.Sources;
using Melange.Library.VerilogA;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.ViewModels;

/// <summary>One part in the Library pane.</summary>
public sealed record LibraryPartItem(PartInfo Part, string SourceName, bool IsKept = false, ProjectModel? Model = null)
{
    public string Name => Part.Name;

    /// <summary>The name without its folder, which the category already shows.</summary>
    public string Title => Part.ShortName;

    public string Description => Part.Description;

    /// <summary>Whether the part editor can have it: a part of the project, or one of the user's model files, which is copied into the project then.</summary>
    public bool CanEdit => IsKept || Part.Source == ImportedModels.SourceId;

    /// <summary>Whether it is a copy of a part that a library may have.</summary>
    public bool CanUpdate => IsKept && Model is null && Part.Source is not (PartDraft.SourceId or ComponentRef.CodeSource);

    /// <summary>Whether it can be deleted here. A code block is a file of the user.</summary>
    public bool CanRemove => IsKept && Part.Source != ComponentRef.CodeSource;

    /// <summary>Whether it goes on a sheet. A model is what a part is given.</summary>
    public bool CanPlace => Model is null;

    /// <summary>
    /// The heading the part is listed under: at most two levels of its category, since LTspice's contributed parts
    /// are up to seven folders deep (<c>Contrib/Wurth/PowerMagnetics/...</c>).
    /// </summary>
    public string Heading { get; } = Part.Category.Length == 0 ? PartCategories.Other : string.Join('/', Part.Category.Split('/').Take(2));

    /// <summary>The rest of the category, when there is any, and the description.</summary>
    public string Detail { get; } = string.Join(" · ", new[] { string.Join(" / ", Part.Category.Split('/').Skip(2)), Part.Description }.Where(t => t.Length > 0));
}

/// <summary>The heading of a category in the Library pane, with the parts it shows when expanded.</summary>
public sealed partial class LibraryCategoryItem(string category, IReadOnlyList<LibraryPartItem> parts, bool isExpanded) : ObservableObject
{
    public string Category { get; } = category;

    public string Title { get; } = category.Replace("/", " / ", StringComparison.Ordinal);

    public IReadOnlyList<LibraryPartItem> Parts { get; } = parts;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = isExpanded;
}

/// <summary>The Library pane: search every library by category, preview the symbol, and place the part.</summary>
public sealed partial class LibraryPaneViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;

    /// <summary>Categories the user expanded or collapsed while not searching.</summary>
    private readonly Dictionary<string, bool> _expanded = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="editor">Where parts are placed.</param>
    /// <param name="onlyIcs">Lists only the parts of a simulator's library that are not basic parts, by kind.</param>
    public LibraryPaneViewModel(SchematicEditorViewModel editor, bool onlyIcs = false)
    {
        OnlyIcs = onlyIcs;
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        Models = new ProjectModelsViewModel(editor);
        Catalog.PartsAdded += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        editor.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(SchematicEditorViewModel.Parts):
                case nameof(SchematicEditorViewModel.Models):
                case nameof(SchematicEditorViewModel.Code):
                    Refresh();
                    break;
                case nameof(SchematicEditorViewModel.Catalog):
                    OnPropertyChanged(nameof(Symbols));
                    break;
                case nameof(SchematicEditorViewModel.Checks):
                    FindNotKept();
                    break;
            }
        };
        Refresh();
        FindNotKept();
    }

    public bool OnlyIcs { get; }

    /// <summary>Whether parts are edited and deleted here; the list of ICs is only to pick from.</summary>
    public bool CanManage => !OnlyIcs;

    /// <summary>The editor for the project's models.</summary>
    public ProjectModelsViewModel Models { get; }

    public LibraryCatalog Catalog => _editor.Library;

    /// <summary>The symbols of <see cref="Catalog"/> and of the project's own parts.</summary>
    public BlockCatalog Symbols => _editor.Catalog;

    /// <summary>The imported parts on the sheets that only this computer has.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotKept), nameof(NotKeptText))]
    public partial IReadOnlyList<ComponentRef> NotKept { get; private set; } = [];

    public bool HasNotKept => NotKept.Count > 0;

    public string NotKeptText => NotKept.Count == 1 ? "1 imported part is only on this computer, not in the project." : $"{NotKept.Count} imported parts are only on this computer, not in the project.";

    /// <summary>Says how an action on a part went: whether something changed, a title and an explanation.</summary>
    public Action<bool, string, string>? Report { get; set; }

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    /// <summary>The selected row: a <see cref="LibraryPartItem"/> or a <see cref="LibraryCategoryItem"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selected))]
    public partial object? SelectedRow { get; set; }

    /// <summary>The selected part; null when nothing or a category is selected.</summary>
    public LibraryPartItem? Selected => SelectedRow as LibraryPartItem;

    /// <summary>A sheet with just the selected part, for the preview.</summary>
    [ObservableProperty]
    public partial Sheet? Preview { get; private set; }

    /// <summary>Every matching part, also those in collapsed categories, in the order of the categories.</summary>
    public IReadOnlyList<LibraryPartItem> Parts { get; private set; } = [];

    /// <summary>What the list shows: each <see cref="LibraryCategoryItem"/>, followed by its parts when it is expanded.</summary>
    public AvaloniaList<object> Rows { get; } = [];

    public bool IsEmpty => Parts.Count == 0;

    private bool IsSearching => !string.IsNullOrWhiteSpace(Query);

    /// <summary>Shows a part and selects it, with its category opened; false when it is not listed.</summary>
    public bool Show(PartInfo part)
    {
        ArgumentNullException.ThrowIfNull(part);
        Query = "";
        Refresh();
        if (Rows.OfType<LibraryCategoryItem>().FirstOrDefault(c => c.Parts.Any(p => p.Part.Reference == part.Reference)) is not { } category)
        {
            return false;
        }

        SetExpanded(category, true);
        SelectedRow = category.Parts.First(p => p.Part.Reference == part.Reference);
        return true;
    }

    /// <summary>Starts placing the selected part in the editor; false when no part is selected.</summary>
    public bool PlaceSelected()
    {
        if (Selected is not { CanPlace: true } item)
        {
            return false;
        }

        _editor.StartPlacing(item.Part);
        return true;
    }

    /// <summary>Copies the imported parts on the sheets into the project.</summary>
    [RelayCommand]
    private void Keep()
    {
        if (NotKept.Select(r => ProjectParts.Copy(r, Catalog)).OfType<ProjectPart>().ToImmutableArray() is { IsEmpty: false } parts)
        {
            Keeping(parts);
            _editor.Apply(new KeepParts(parts));
        }
    }

    /// <summary>Replaces the project's copy of a part by the part as the library has it now.</summary>
    public void Update(LibraryPartItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var reference = new ComponentRef(item.Part.Source, item.Part.Name);
        if (ProjectParts.Copy(reference, Catalog) is not { } part)
        {
            Report?.Invoke(false, $"{item.Title} was not updated", "Its model file is not in the model libraries of this computer.");
        }
        else if (_editor.Parts.Contains(part))
        {
            Report?.Invoke(false, $"{item.Title} is up to date", "The project's copy is the same as the part in the library.");
        }
        else
        {
            Keeping([part]);
            _editor.Apply(new KeepParts([part]));
            Report?.Invoke(true, $"Updated {item.Title}", "The project now has the part as it is in the library.");
        }
    }

    /// <summary>Told which Verilog-A models of the user's own files go into the project, as a project's models need the user's permission to run.</summary>
    public Action<IEnumerable<VerilogAModel>>? KeepingModels { get; set; }

    private void Keeping(IEnumerable<ProjectPart> parts) =>
        KeepingModels?.Invoke(parts.Select(p => BlockCatalog.Read(p)?.Definition.VerilogA).OfType<VerilogAModel>());

    /// <summary>Opens a part in the part editor.</summary>
    public Action<ComponentRef>? EditPart { get; set; }

    public void Edit(LibraryPartItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Model is { } model)
        {
            Models.Open(model);
            return;
        }

        EditPart?.Invoke(new ComponentRef(item.Part.Source, item.Part.Name));
    }

    /// <summary>Asks whether to delete something from the project: the question, what it means, and what the button says.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmRemove { get; set; }

    /// <summary>Takes a part or a model out of the project, when the user agrees.</summary>
    public async Task RemoveAsync(LibraryPartItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var document = _editor.Session.Schematic;
        var reference = new ComponentRef(item.Part.Source, item.Part.Name);
        var (question, answer) = ($"Delete {item.Title}?", "Delete");
        string detail;
        SchematicEdit edit;
        if (item.Model is { } model)
        {
            edit = new SetModel(model, null);
            var count = model.IsSubcircuit ? 0 : document.Sheets.Sum(s => s.Components.Count(c => c.Properties.TryGetValue("model", out var used) && string.Equals(used, model.Name, StringComparison.OrdinalIgnoreCase)));
            detail = count == 0 ? "It is deleted from the project."
                : $"{(count == 1 ? "1 part uses" : $"{count} parts use")} this model, and can't be simulated without it.";
        }
        else
        {
            edit = new RemovePart(reference);
            var count = ProjectParts.CountOf(document, reference);
            var isInLibrary = !ProjectParts.IsOwn(reference) && Catalog.Find(reference.ToString()) is not null;
            if (isInLibrary)
            {
                (question, answer) = ($"Remove {item.Title} from the project?", "Remove");
            }

            detail = isInLibrary ? "The project's copy is deleted, with any changes to it. The part stays in your model library, and the sheets use that one."
                : count == 0 ? "It is only in this project."
                : $"{(count == 1 ? "1 is" : $"{count} are")} on the sheets, and can't be simulated without it.";
        }

        if (ConfirmRemove is not { } confirm || await confirm(question, detail, answer).ConfigureAwait(true))
        {
            _editor.Apply(edit);
        }
    }

    /// <summary>Shows or hides the parts of a category. Outside a search the choice is kept until the app closes.</summary>
    public void SetExpanded(LibraryCategoryItem category, bool expanded)
    {
        ArgumentNullException.ThrowIfNull(category);
        var index = Rows.IndexOf(category);
        if (index < 0 || category.IsExpanded == expanded)
        {
            return;
        }

        category.IsExpanded = expanded;
        if (!IsSearching)
        {
            _expanded[category.Category] = expanded;
        }

        if (expanded)
        {
            Rows.InsertRange(index + 1, category.Parts);
        }
        else
        {
            if (Selected is { } part && category.Parts.Contains(part))
            {
                SelectedRow = category;
            }

            Rows.RemoveRange(index + 1, category.Parts.Count);
        }
    }

    /// <summary>Selects the next or previous part shown, passing over the categories.</summary>
    public void SelectNextPart(bool forward)
    {
        var step = forward ? 1 : -1;
        var start = SelectedRow is null ? -1 : Rows.IndexOf(SelectedRow);
        for (var i = start + step; i >= 0 && i < Rows.Count; i += step)
        {
            if (Rows[i] is LibraryPartItem)
            {
                SelectedRow = Rows[i];
                return;
            }
        }
    }

    partial void OnQueryChanged(string value) => Refresh();

    partial void OnSelectedRowChanged(object? value) =>
        Preview = value is LibraryPartItem { CanPlace: true, Part: var part }
            ? new Sheet(ObjectId.NewId(), "Preview").With(new ComponentInstance(ObjectId.NewId(), new ComponentRef(part.Source, part.Name), "", GridPoint.Origin))
            : null;

    private void FindNotKept()
    {
        var found = OnlyIcs ? [] : ProjectParts.NotKept(_editor.Session.Schematic, Catalog);
        if (!found.SequenceEqual(NotKept))
        {
            NotKept = found;
        }
    }

    private void Refresh()
    {
        var keep = SelectedRow;
        var names = Catalog.Sources.ToDictionary(s => s.Id, s => s.DisplayName, StringComparer.Ordinal);
        var own = ProjectParts.List(_editor.Session.Schematic).ToList();
        var models = new Dictionary<PartInfo, ProjectModel>();
        foreach (var model in _editor.Models.Where(_ => !OnlyIcs).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            var (source, kind) = model.IsSubcircuit ? ("subcircuit", "Subcircuit") : ("model", $"{model.Type} model".Trim());
            models[new PartInfo(source, model.Name, kind, ProjectParts.Category)] = model;
        }

        own.AddRange(models.Keys);
        var groups = Catalog.Search(Query.Trim(), own)
            .Select(p => p.Category == ProjectParts.Category ? new LibraryPartItem(p, "Project", true, models.GetValueOrDefault(p)) : new LibraryPartItem(p, names.GetValueOrDefault(p.Source, p.Source)))
            .Where(p => !OnlyIcs || (p.Heading != PartCategories.Other && !PartCategories.Basic.Contains(p.Heading.Split('/')[0], StringComparer.OrdinalIgnoreCase)))
            .GroupBy(p => p.Heading, StringComparer.OrdinalIgnoreCase);

        // A search keeps the category of its best match first, so Enter places that match.
        if (!IsSearching)
        {
            groups = groups.OrderBy(g => Rank(g.Key)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        }

        var categories = groups.Select(g => new LibraryCategoryItem(g.Key, [.. g], IsSearching || StartsExpanded(g.Key))).ToList();
        Parts = [.. categories.SelectMany(c => c.Parts)];
        Rows.Clear();
        Rows.AddRange(categories.SelectMany(c => c.IsExpanded ? c.Parts.Prepend<object>(c) : [c]));

        SelectedRow = keep switch
        {
            LibraryPartItem part => Rows.FirstOrDefault(r => r.Equals(part)),
            LibraryCategoryItem category when !IsSearching => categories.Find(c => c.Category.Equals(category.Category, StringComparison.OrdinalIgnoreCase)),
            _ => null,
        } ?? Rows.FirstOrDefault(r => r is LibraryPartItem);
        OnPropertyChanged(nameof(Parts));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Basic parts are in view at once; the long lists of a simulator's library open on demand.</summary>
    private bool StartsExpanded(string category) =>
        _expanded.TryGetValue(category, out var expanded) ? expanded : category is PartCategories.Imported or ProjectParts.Category || PartCategories.Basic.Contains(category, StringComparer.OrdinalIgnoreCase);

    private static int Rank(string category)
    {
        if (category == ProjectParts.Category)
        {
            return -1;
        }

        for (var i = 0; i < PartCategories.Basic.Count; i++)
        {
            if (PartCategories.Basic[i].Equals(category, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        // The user's own files come before a simulator's library.
        return category == PartCategories.Other ? int.MaxValue
            : category == ImportedModels.BuildingBlocks ? PartCategories.Basic.Count + 1
            : category.Split('/')[0] == PartCategories.Imported ? PartCategories.Basic.Count
            : PartCategories.Basic.Count + 2;
    }
}
