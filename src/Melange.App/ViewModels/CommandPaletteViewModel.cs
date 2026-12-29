using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.App.Commands;
using Melange.Application;
using Melange.Application.Commands;

namespace Melange.App.ViewModels;

/// <summary>One line of the command palette.</summary>
/// <param name="Title">What it does.</param>
/// <param name="Detail">The category, or the folder of a recent file.</param>
/// <param name="Shortcut">The shortcut as shown, or "".</param>
/// <param name="IsEnabled">Whether it can run now.</param>
/// <param name="Run">Runs it.</param>
public sealed record PaletteItem(string Title, string Detail, string Shortcut, bool IsEnabled, Action Run)
{
    public bool HasShortcut => Shortcut.Length > 0;
}

/// <summary>
/// The command palette: fuzzy search over every registered command, the recent files and the examples,
/// keyboard only (type, Up and Down, Enter, Esc).
/// </summary>
public sealed partial class CommandPaletteViewModel(CommandRouter router, Func<IReadOnlyList<string>> recentFiles, Action<string> openFile,
    Func<IReadOnlyList<Example>> examples, Action<Example> openExample) : ObservableObject
{
    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    public partial PaletteItem? Selected { get; set; }

    public ObservableCollection<PaletteItem> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    public void Open()
    {
        Query = "";
        Refresh();
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    /// <summary>Moves the selection by <paramref name="delta"/> lines, wrapping around.</summary>
    public void Move(int delta)
    {
        if (Items.Count == 0)
        {
            return;
        }

        var index = Selected is null ? -1 : Items.IndexOf(Selected);
        Selected = Items[(((index + delta) % Items.Count) + Items.Count) % Items.Count];
    }

    /// <summary>Closes the palette and runs the selected line, if it can run.</summary>
    public bool RunSelected()
    {
        if (Selected is not { IsEnabled: true } item)
        {
            return false;
        }

        Close();
        item.Run();
        return true;
    }

    partial void OnQueryChanged(string value) => Refresh();

    private void Refresh()
    {
        var candidates = new List<(PaletteItem Item, int Score, int Order)>();
        var order = 0;
        foreach (var command in router.Registry.All)
        {
            if (command.Id == AppCommands.CommandPalette)
            {
                continue;
            }

            var score = Best(FuzzyMatch.Score(Query, command.Title), FuzzyMatch.Score(Query, $"{command.Category} {command.Title}"));
            if (score is not null)
            {
                var id = command.Id;
                var item = new PaletteItem(command.Title, command.Category, Gestures.Display(router.Registry.ShownShortcut(id)),
                    router.CanExecute(id), () => router.Execute(id));
                candidates.Add((item, score.Value, order++));
            }
        }

        foreach (var path in recentFiles())
        {
            var name = Path.GetFileName(path);
            if (FuzzyMatch.Score(Query, name) is { } score)
            {
                var file = path;
                candidates.Add((new PaletteItem($"Open recent: {name}", Path.GetDirectoryName(path) ?? "", "", true, () => openFile(file)), score, order++));
            }
        }

        foreach (var example in examples())
        {
            var title = $"Open example: {example.Title}";
            if (Best(FuzzyMatch.Score(Query, example.Title), FuzzyMatch.Score(Query, title)) is { } score)
            {
                candidates.Add((new PaletteItem(title, example.Description, "", true, () => openExample(example)), score, order++));
            }
        }

        Items.Clear();
        foreach (var (item, _, _) in candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Order))
        {
            Items.Add(item);
        }

        Selected = Items.FirstOrDefault(i => i.IsEnabled) ?? Items.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static int? Best(int? a, int? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);
}
