using Avalonia.Headless;
using Avalonia.Styling;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Models;
using Melange.Application.Settings;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;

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

        public string? Folder { get; set; }

        public Task<string?> PickModelFolderAsync() => Task.FromResult(Folder);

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
        window.UseSettings(new SettingsService(new SettingsStore(Path.Combine(_folder, "settings.json"))));
        window.SettingsPage.Theme = theme == ThemeVariant.Dark ? ThemePreference.Dark : ThemePreference.Light;
        await window.UseModelsAsync();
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
        await Until(() => window.LibraryPane.Selected?.Part.Source == ImportedModels.SourceId);
        window.Settle();

        Assert.Equal("amp.lib/AMP", window.LibraryPane.Selected!.Name);
        Assert.Equal("Imported amp.lib: 3 parts", Last(window).Title);
        Assert.Contains(PartCategories.Imported, window.LibraryPane.Rows.OfType<LibraryCategoryItem>().Select(c => c.Category));
        using var frame = window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "import-models-" + theme);

        Assert.True(window.LibraryPane.PlaceSelected());
        window.Close();
    });

    [Fact]
    public Task A_project_keeps_the_parts_it_uses() => Headless.RunAsync(async () =>
    {
        var file = Vendor("amp.lib", OpAmp);
        var window = await Window(new FakeDialogs());
        await window.ImportModelsAsync([file]);
        var (editor, pane) = (window.Editor, window.LibraryPane);
        var amp = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("models:amp.lib/AMP"), "U1", GridPoint.Origin);
        Assert.False(pane.HasNotKept);

        editor.Apply(new AddObjects(editor.Sheet!.Id, [amp]));
        window.Settle();
        Assert.True(pane.HasNotKept);
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "project-parts-offer");
        }

        pane.KeepCommand.Execute(null);
        window.Settle();
        Assert.False(pane.HasNotKept);
        var kept = Assert.Single(pane.Rows.OfType<LibraryPartItem>(), p => p.IsKept);
        Assert.Single(pane.Parts, p => p.Name == "amp.lib/AMP");
        pane.SelectedRow = kept;
        window.Settle();
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "project-parts");
        }

        pane.Update(kept);
        Assert.Equal("AMP is up to date", Last(window).Title);

        // On another computer: no model files.
        await RemoveLibrary();
        Assert.True(pane.Parts.Single(p => p.Name == "amp.lib/AMP").IsKept);
        Assert.DoesNotContain(editor.Checks!.Diagnostics, d => d.Code == DesignChecks.MissingSymbol);
        pane.Update(kept);
        Assert.Equal("AMP was not updated", Last(window).Title);

        var answer = false;
        List<string> asked = [];
        pane.ConfirmRemove = (question, detail, _) =>
        {
            asked.Add($"{question} {detail}");
            return Task.FromResult(answer);
        };
        await pane.RemoveAsync(kept);
        Assert.Contains(pane.Parts, p => p.Name == "amp.lib/AMP");
        Assert.Equal("Delete AMP? 1 is on the sheets, and can't be simulated without it.", Assert.Single(asked));
        answer = true;
        await pane.RemoveAsync(kept);
        Assert.DoesNotContain(pane.Parts, p => p.Name == "amp.lib/AMP");
        Assert.Contains(editor.Checks!.Diagnostics, d => d.Code == DesignChecks.MissingSymbol);
        editor.Undo();
        Assert.Contains(pane.Parts, p => p.Name == "amp.lib/AMP");
        window.Close();

        async Task RemoveLibrary()
        {
            await window.AddLibraryAsync(new ImportedModels([]));
            window.Settle();
        }
    });

    [Fact]
    public Task A_file_without_parts_says_why() => Headless.RunAsync(async () =>
    {
        var window = await Window(new FakeDialogs());

        await window.ImportModelsAsync([Vendor("secret.lib", "* LTspice Encrypted File\n* Begin:\n 50 3C"), Path.Combine(_folder, "gone.lib")]);

        Assert.Equal("Could not import gone.lib", Last(window).Title);
        Assert.Contains(((MainWindowViewModel)window.DataContext!).Notifications.History, n => n.Title == "No parts in secret.lib");
        Assert.Empty(Paths(window));
        window.Close();
    });

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public Task Settings_list_the_files_and_folders(string theme) => Headless.RunAsync(async () =>
    {
        Vendor("a.lib", ".MODEL ONE D", "library/diodes");
        Vendor("a.lib", ".MODEL TWO D\n.MODEL THREE D", "library/fast");
        var library = Path.Combine(_folder, "library");
        var amp = Vendor("amp.lib", OpAmp);
        var window = await Window(new FakeDialogs { Models = [amp], Folder = library }, theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        window.Commands.Execute(AppCommands.ModelSettings);
        var page = window.SettingsPage.Models;
        Assert.Empty(page.Rows);

        await page.PickFolderCommand.ExecuteAsync(null);
        await page.PickFilesCommand.ExecuteAsync(null);

        Assert.Equal([(library, "3 parts in 2 files"), (amp, "3 parts")], page.Rows.Select(r => (r.Path, r.Status)));
        Assert.Equal(6, Imported(window).Count);

        // A file of the folder is in the list already.
        await window.ImportModelsAsync([Path.Combine(library, "fast", "a.lib")]);
        Assert.Equal([library, amp], Paths(window));
        Assert.Equal("fast/a.lib/TWO", window.LibraryPane.Selected!.Name);

        // Files that went away are said, and come off the list only by hand.
        File.Delete(amp);
        await window.UseModelsAsync();
        window.Settle();
        Assert.Equal((true, "Not found. Its parts are missing until it is back."), (page.Rows[1].IsProblem, page.Rows[1].Status));
        using var frame = window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, "settings-models-" + theme);

        await page.Rows[0].RemoveCommand.ExecuteAsync(null);
        Assert.Equal([amp], Paths(window));
        Assert.Empty(Imported(window));
        Assert.True(File.Exists(Path.Combine(library, "fast", "a.lib")));
        await Until(() => window.LibraryPane.Selected?.Part.Source != ImportedModels.SourceId);
        window.Close();
    });

    [Fact]
    public Task What_adds_nothing_is_not_kept_in_the_list() => Headless.RunAsync(async () =>
    {
        var window = await Window(new FakeDialogs());
        var first = Vendor("a.lib", ".MODEL ONE D");

        await window.ImportModelsAsync([first, Vendor("a.lib", ".MODEL TWO D", "other")]);
        Assert.Equal("a.lib is not used", Last(window).Title);

        await window.ImportModelsAsync([Directory.CreateDirectory(Path.Combine(_folder, "empty")).FullName]);
        Assert.Equal("No parts in empty", Last(window).Title);

        Assert.Equal([first], Paths(window));
        Assert.Equal(["a.lib/ONE"], Imported(window));
        window.Close();
    });

    private static List<string> Paths(MainWindow window) => [.. window.SettingsPage.Models.Rows.Select(r => r.Path)];

    private static List<string> Imported(MainWindow window) =>
        [.. window.Editor.Library.Parts.Where(p => p.Source == ImportedModels.SourceId).Select(p => p.Name)];

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }
}
