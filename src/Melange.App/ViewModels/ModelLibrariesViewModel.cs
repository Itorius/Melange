using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Application.Models;

namespace Melange.App.ViewModels;

/// <summary>The Model libraries section of the settings: the user's model files and folders, and what is in them.</summary>
public sealed partial class ModelLibrariesViewModel : ObservableObject
{
    public ObservableCollection<ModelLibraryRow> Rows { get; } = [];

    /// <summary>Asks for files and adds them; given by the window, as are the others.</summary>
    public Func<Task>? AddFiles { get; set; }

    /// <summary>Asks for a folder and adds it.</summary>
    public Func<Task>? AddFolder { get; set; }

    /// <summary>Takes a file or folder off the list.</summary>
    public Func<string, Task>? RemoveLibrary { get; set; }

    /// <summary>Shows a list, and what a scan of it found; null while that goes on.</summary>
    public void Show(IReadOnlyList<string> paths, IReadOnlyList<ModelLibraryReport>? reports)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Rows.Clear();
        for (var i = 0; i < paths.Count; i++)
        {
            Rows.Add(new ModelLibraryRow(paths[i], reports is not null && i < reports.Count ? reports[i] : null, path => RemoveLibrary?.Invoke(path) ?? Task.CompletedTask));
        }
    }

    [RelayCommand]
    private Task PickFilesAsync() => AddFiles?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task PickFolderAsync() => AddFolder?.Invoke() ?? Task.CompletedTask;
}

/// <summary>One file or folder of the user's model libraries.</summary>
public sealed partial class ModelLibraryRow(string path, ModelLibraryReport? report, Func<string, Task> remove)
{
    public string Path { get; } = path;

    public bool IsProblem { get; } = report is { Parts: 0 };

    public string Status { get; } = report switch
    {
        null => "Reading…",
        { Exists: false } => "Not found. Its parts are missing until it is back.",
        { Parts: 0 } => "No parts that can be used",
        _ => Count(report),
    };

    /// <summary><c>1 part</c>, or <c>62,475 parts in 1,945 files</c>.</summary>
    internal static string Count(ModelLibraryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var parts = report.Parts == 1 ? "1 part" : string.Create(CultureInfo.InvariantCulture, $"{report.Parts:N0} parts");
        return report.Files == 1 ? parts : string.Create(CultureInfo.InvariantCulture, $"{parts} in {report.Files:N0} files");
    }

    [RelayCommand]
    private Task RemoveAsync() => remove(Path);
}
