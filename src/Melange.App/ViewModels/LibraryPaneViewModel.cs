using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library.Sources;
using Melange.Schematic;

namespace Melange.App.ViewModels;

/// <summary>One part in the Library pane.</summary>
public sealed record LibraryPartItem(PartInfo Part, string SourceName)
{
    public string Name => Part.Name;

    public string Description => Part.Description;
}

/// <summary>The Library pane: search every library, preview the symbol, and place the part.</summary>
public sealed partial class LibraryPaneViewModel : ObservableObject
{
    private readonly SchematicEditorViewModel _editor;

    public LibraryPaneViewModel(SchematicEditorViewModel editor)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        Catalog.PartsAdded += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public LibraryCatalog Catalog => _editor.Library;

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    public partial LibraryPartItem? Selected { get; set; }

    /// <summary>A sheet with just the selected part, for the preview.</summary>
    [ObservableProperty]
    public partial Sheet? Preview { get; private set; }

    public ObservableCollection<LibraryPartItem> Parts { get; } = [];

    public bool IsEmpty => Parts.Count == 0;

    /// <summary>Starts placing the selected part in the editor; false when nothing is selected.</summary>
    public bool PlaceSelected()
    {
        if (Selected is not { } item)
        {
            return false;
        }

        _editor.StartPlacing(item.Part);
        return true;
    }

    partial void OnQueryChanged(string value) => Refresh();

    partial void OnSelectedChanged(LibraryPartItem? value) =>
        Preview = value is null
            ? null
            : new Sheet(ObjectId.NewId(), "Preview").With(new ComponentInstance(ObjectId.NewId(), new ComponentRef(value.Part.Source, value.Part.Name), "", GridPoint.Origin));

    private void Refresh()
    {
        var keep = Selected?.Part;
        var names = Catalog.Sources.ToDictionary(s => s.Id, s => s.DisplayName, StringComparer.Ordinal);
        Parts.Clear();
        foreach (var part in Catalog.Search(Query.Trim()))
        {
            Parts.Add(new LibraryPartItem(part, names.GetValueOrDefault(part.Source, part.Source)));
        }

        Selected = Parts.FirstOrDefault(p => p.Part == keep) ?? Parts.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }
}
