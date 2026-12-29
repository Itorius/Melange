using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Models;
using Melange.Library;

namespace Melange.App.Tests;

/// <summary>Importing model files, from the command to the part in the Library pane. The files are written for these tests.</summary>
public sealed class ImportModelsTests : IDisposable
{
    private const string OpAmp = """
        *            non-inverting input
        *            |  inverting input
        *            |  |  positive supply
        *            |  |  |  negative supply
        *            |  |  |  |  output
        *            |  |  |  |  |
        .SUBCKT AMP  1  2  99 50 28 PARAMS: GAIN=100k
        E1 28 0 1 2 {GAIN}
        .ENDS
        .SUBCKT DRIVER VIN EN OUT GND
        R1 VIN OUT 1k
        .ENDS
        .MODEL DX D(IS=1f)
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("melange-import-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class FakeDialogs : IFileDialogs
    {
        public IReadOnlyList<string> Models { get; set; } = [];

        public Task<string?> PickResultFileAsync() => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<string>> PickModelFilesAsync() => Task.FromResult(Models);
    }

    private string Vendor(string name, string text, string folder = "vendor")
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, folder)).FullName, name);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<MainWindow> Window(FakeDialogs dialogs, ThemeVariant? theme = null)
    {
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = theme };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), dialogs);
        window.Show();
        await window.UseModelsAsync(new ImportedModels(Path.Combine(_folder, "models")));
        window.Settle();
        return window;
    }

    private static NotificationCenterItem Last(MainWindow window)
    {
        var last = ((MainWindowViewModel)window.DataContext!).Notifications.History[0];
        return new(last.Title, last.Message ?? "");
    }

    private sealed record NotificationCenterItem(string Title, string Message);

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task An_imported_file_shows_its_part_ready_to_place(string theme) => Headless.RunAsync(async () =>
    {
        var window = await Window(new FakeDialogs { Models = [Vendor("amp.lib", OpAmp)] }, theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light);

        window.Commands.Execute(AppCommands.ImportModels);
        await Until(() => window.LibraryPane.IsImportedSelected);
        window.Settle();

        Assert.Equal("amp.lib/AMP", window.LibraryPane.Selected!.Name);
        Assert.Equal("Imported amp.lib: 3 parts", Last(window).Title);
        Assert.Contains(PartCategories.Imported, window.LibraryPane.Rows.OfType<LibraryCategoryItem>().Select(c => c.Category));
        Assert.True(Button(window, "RemoveButton").IsVisible);
        using var frame = window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "import-models-" + theme);

        Assert.True(window.LibraryPane.PlaceSelected());
        window.Close();
    });

    [Fact]
    public Task A_file_without_parts_says_why() => Headless.RunAsync(async () =>
    {
        var window = await Window(new FakeDialogs());

        await window.ImportModelsAsync([Vendor("secret.lib", "* LTspice Encrypted File\n* Begin:\n 50 3C"), Path.Combine(_folder, "gone.lib")]);

        Assert.Equal("Could not import gone.lib", Last(window).Title);
        Assert.Contains(((MainWindowViewModel)window.DataContext!).Notifications.History, n => n.Title == "No parts in secret.lib");
        Assert.False(window.LibraryPane.IsImportedSelected);
        window.Close();
    });

    [Fact]
    public Task Replacing_and_removing_a_file_ask_first() => Headless.RunAsync(async () =>
    {
        var window = await Window(new FakeDialogs());
        await window.ImportModelsAsync([Vendor("a.lib", ".MODEL ONE D")]);
        var other = Vendor("a.lib", ".MODEL TWO D", "other");
        var asked = new List<string>();
        var answer = false;
        window.ConfirmReplaceModels = files => Answer(string.Join(",", files));
        window.ConfirmRemoveModels = Answer;

        await window.ImportModelsAsync([other]);
        Assert.Equal(["a.lib/ONE"], Imported(window));

        answer = true;
        await window.ImportModelsAsync([other]);
        Assert.Equal(["a.lib/TWO"], Imported(window));

        answer = false;
        Button(window, "RemoveButton").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        await Until(() => asked.Count == 3);
        Assert.Equal(["a.lib/TWO"], Imported(window));

        answer = true;
        Button(window, "RemoveButton").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        await Until(() => !window.LibraryPane.IsImportedSelected);
        Assert.Equal(["a.lib", "a.lib", "a.lib", "a.lib"], asked);
        Assert.Empty(Imported(window));
        window.Close();

        Task<bool> Answer(string file)
        {
            asked.Add(file);
            return Task.FromResult(answer);
        }
    });

    private static List<string> Imported(MainWindow window) =>
        [.. window.Editor.Library.Parts.Where(p => p.Source == ImportedModels.SourceId).Select(p => p.Name)];

    private static Button Button(MainWindow window, string name)
    {
        window.Settle();
        return window.GetVisualDescendants().OfType<LibraryPane>().First().GetVisualDescendants().OfType<Button>().First(b => b.Name == name);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }
}
