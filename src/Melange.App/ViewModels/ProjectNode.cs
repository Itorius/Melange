using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Core;
using Melange.Schematic.Hierarchy;

namespace Melange.App.ViewModels;

/// <summary>What a row of the Project pane is.</summary>
public enum ProjectNodeKind
{
    Schematics,
    Simulations,
    Files,
    Sheet,
    Profile,
    Run,
    File,
}

/// <summary>A row of the Project pane. It stays the same object while what it stands for exists, so the tree keeps its state.</summary>
public sealed partial class ProjectNode(string key, ProjectNodeKind kind) : ObservableObject
{
    /// <summary>What the row stands for, unique among its siblings.</summary>
    public string Key { get; } = key;

    public ProjectNodeKind Kind { get; } = kind;

    public bool IsGroup => Kind is ProjectNodeKind.Schematics or ProjectNodeKind.Simulations or ProjectNodeKind.Files;

    public bool IsSheet => Kind == ProjectNodeKind.Sheet;

    public bool IsProfile => Kind == ProjectNodeKind.Profile;

    public bool IsRun => Kind == ProjectNodeKind.Run;

    public bool IsFile => Kind == ProjectNodeKind.File;

    [ObservableProperty]
    public partial string Title { get; internal set; } = "";

    /// <summary>A few words after the title, such as a run's size.</summary>
    [ObservableProperty]
    public partial string Detail { get; internal set; } = "";

    [ObservableProperty]
    public partial string? Tip { get; internal set; }

    /// <summary>The sheet that is open, the profile Run runs, or the results that are shown.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; internal set; }

    /// <summary>A run that failed, or a file that is gone.</summary>
    [ObservableProperty]
    public partial bool HasProblem { get; internal set; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    public ObservableCollection<ProjectNode> Children { get; } = [];

    /// <summary>The sheet, for a sheet or a block.</summary>
    internal ObjectId Sheet { get; set; }

    /// <summary>The blocks the sheet is seen through.</summary>
    internal BlockPath Path { get; set; } = BlockPath.Root;

    internal RunItemViewModel? Run { get; set; }

    /// <summary>The full path of a result file.</summary>
    internal string? FilePath { get; set; }

    /// <summary>Makes the children those of <paramref name="wanted"/>, in that order, keeping the ones that are there already.</summary>
    internal void Update<T>(IEnumerable<T> wanted, Func<T, string> keyOf, ProjectNodeKind childKind, Action<ProjectNode, T> fill)
    {
        var index = 0;
        foreach (var item in wanted)
        {
            var childKey = keyOf(item);
            var at = -1;
            for (var i = index; i < Children.Count && at < 0; i++)
            {
                at = Children[i].Key == childKey ? i : -1;
            }

            if (at < 0)
            {
                Children.Insert(index, new ProjectNode(childKey, childKind));
            }
            else if (at != index)
            {
                Children.Move(at, index);
            }

            fill(Children[index], item);
            index++;
        }

        while (Children.Count > index)
        {
            Children.RemoveAt(Children.Count - 1);
        }
    }
}

/// <summary>Something that can be done with a row of the Project pane.</summary>
/// <param name="Label">What the menu says.</param>
/// <param name="Run">Does it; null when it cannot be done now.</param>
/// <param name="StartsGroup">Whether a line goes above it.</param>
public sealed record ProjectAction(string Label, Action? Run, bool StartsGroup = false);
