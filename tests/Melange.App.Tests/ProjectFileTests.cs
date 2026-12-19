using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Application.Autosave;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

public sealed class ProjectFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("melange-app-projects-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string State => Path.Combine(_folder, "state");

    private sealed class FakeDialogs : IFileDialogs
    {
        public string? SaveAs { get; set; }

        public string? Suggested { get; private set; }

        public Task<string?> PickResultFileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickProjectSaveFileAsync(string suggestedName)
        {
            Suggested = suggestedName;
            return Task.FromResult(SaveAs);
        }
    }

    private MainWindow Window(FakeDialogs dialogs)
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        var settings = new SettingsService(new Melange.Application.Settings.SettingsStore(Path.Combine(_folder, "settings", "settings.json")));
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), dialogs, settings);
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        window.Settle();
        return window;
    }

    private static ComponentInstance AddResistor(SchematicEditorViewModel editor, string value = "1k")
    {
        var r1 = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), "R1", new GridPoint(0, 0))
        {
            Properties = PropertyBag.Create(("value", value)),
        };
        editor.Apply(new AddObjects(editor.Sheet!.Id, [r1]));
        return r1;
    }

    private static string TabTitle(MainWindow window) => window.Workbench.Find(WorkbenchIds.SchematicDocument)!.Title;

    [Fact]
    public Task Save_as_save_new_and_open_with_the_dirty_marker() => Headless.RunAsync(async () =>
    {
        var dialogs = new FakeDialogs { SaveAs = Path.Combine(_folder, "rc") };
        var window = Window(dialogs);
        var editor = window.Editor;
        Assert.Equal("Untitled", TabTitle(window));

        var r1 = AddResistor(editor);
        Assert.Equal("Untitled \u2022", TabTitle(window));
        Assert.Equal("Untitled \u2022 - Melange", ((MainWindowViewModel)window.DataContext!).Title);

        // Ctrl+S on a project without a file asks where to save it.
        Assert.True(window.Commands.Execute(AppCommands.Save));
        window.Settle();
        Assert.Equal("Untitled", dialogs.Suggested);
        var file = Path.Combine(_folder, "rc.mproj");
        Assert.True(File.Exists(file));
        Assert.Equal(file, editor.Session.Path);
        Assert.Equal("rc", TabTitle(window));
        Assert.Contains(file, ((MainWindowViewModel)window.DataContext!).RecentFiles);

        editor.Apply(new SetProperty(editor.Sheet!.Id, r1.Id, "value", "2k"));
        Assert.Equal("rc \u2022", TabTitle(window));
        Assert.True(await window.SaveProjectAsync());
        Assert.Equal("rc", TabTitle(window));

        Assert.True(await window.NewProjectAsync());
        Assert.Empty(editor.Sheet!.Components);
        Assert.Equal("Untitled", TabTitle(window));
        Assert.False(editor.CanUndo);

        Assert.Null(await window.OpenProjectAsync(file));
        Assert.Equal("2k", editor.Sheet!.Get<ComponentInstance>(r1.Id).Properties["value"]);
        Assert.Equal("rc", TabTitle(window));
        Assert.False(editor.IsDirty);
        window.Close();
    });

    [Fact]
    public Task Unsaved_changes_are_asked_about_first() => Headless.RunAsync(async () =>
    {
        var window = Window(new FakeDialogs());
        var editor = window.Editor;
        var asked = new List<string>();
        var answer = UnsavedChoice.Cancel;
        window.ConfirmUnsaved = name =>
        {
            asked.Add(name);
            return Task.FromResult(answer);
        };

        AddResistor(editor);
        Assert.False(await window.NewProjectAsync());
        Assert.Single(editor.Sheet!.Components);
        Assert.Equal(["Untitled"], asked);

        // Save with no file, and the picker cancelled: nothing is lost.
        answer = UnsavedChoice.Save;
        Assert.False(await window.NewProjectAsync());
        Assert.Single(editor.Sheet!.Components);

        answer = UnsavedChoice.Discard;
        Assert.True(await window.NewProjectAsync());
        Assert.Empty(editor.Sheet!.Components);

        // A clean project is replaced without asking.
        Assert.True(await window.NewProjectAsync());
        Assert.Equal(3, asked.Count);
        window.Close();
    });

    [Fact]
    public Task A_project_file_opens_from_the_open_command_and_a_bad_one_is_reported() => Headless.RunAsync(async () =>
    {
        var window = Window(new FakeDialogs());
        var viewModel = (MainWindowViewModel)window.DataContext!;
        var source = DocumentSession.New(new Melange.IO.Project("rc") { Schematic = SchematicDocument.Empty.AddSheet(new Sheet(ObjectId.NewId(), "Main")) });
        var file = Path.Combine(_folder, "rc.mproj");
        source.Save(file);

        await viewModel.OpenAsync(file);
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(file, window.Editor.Session.Path);
        Assert.Contains(file, viewModel.RecentFiles);
        Assert.Null(viewModel.Dataset);

        var bad = Path.Combine(_folder, "bad.mproj");
        File.WriteAllText(bad, "{ not json");
        await viewModel.OpenAsync(bad);
        Assert.StartsWith("Could not open bad.mproj", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(file, window.Editor.Session.Path);

        // The failure is a toast, with what went wrong below its title; opening the good one again takes it away.
        var toast = Assert.Single(viewModel.Notifications.Toasts);
        Assert.Equal("Could not open bad.mproj", toast.Title);
        Assert.False(string.IsNullOrEmpty(toast.Message));
        await viewModel.OpenAsync(file);
        Assert.Empty(viewModel.Notifications.Toasts);
        window.Close();
    });

    [Fact]
    public Task After_a_crash_the_autosaved_changes_are_offered_back() => Headless.RunAsync(async () =>
    {
        // First run: the project is saved, changed, autosaved, and then the app dies.
        var file = Path.Combine(_folder, "rc.mproj");
        var first = Window(new FakeDialogs());
        first.Autosave = new AutosaveStore(State, int.MaxValue - 11, 1);
        var r1 = AddResistor(first.Editor);
        Assert.True(first.SaveProjectAs(file));
        var sheet = Directory.GetFiles(Path.Combine(_folder, "sheets")).Single();
        var saved = File.ReadAllBytes(sheet);
        Assert.False(await first.AutosaveAsync()); // nothing unsaved

        first.Editor.Apply(new SetProperty(first.Editor.Sheet!.Id, r1.Id, "value", "4k7"));
        Assert.True(await first.AutosaveAsync());
        Assert.Equal(saved, File.ReadAllBytes(sheet)); // autosave never writes the project's files
        first.Close();

        // Next start: the copy is offered; recovering it gives the changed project, not yet saved.
        var second = Window(new FakeDialogs());
        second.Autosave = new AutosaveStore(State);
        RecoveryEntry? offered = null;
        second.ConfirmRecover = entry =>
        {
            offered = entry;
            return Task.FromResult(true);
        };

        Assert.True(await second.OfferRecoveryAsync());
        Assert.Equal("rc.mproj", offered!.DisplayName);
        Assert.Equal("4k7", second.Editor.Sheet!.Get<ComponentInstance>(r1.Id).Properties["value"]);
        Assert.True(second.Editor.IsDirty);
        Assert.Equal(file, second.Editor.Session.Path);
        Assert.Equal("rc \u2022", TabTitle(second));
        Assert.Empty(second.Autosave.Pending());

        // Saved, the copy is gone and the project file has the change.
        Assert.True(await second.SaveProjectAsync());
        Assert.False(Directory.Exists(second.Autosave.Root) && Directory.EnumerateDirectories(second.Autosave.Root).Any());
        Assert.NotEqual(saved, File.ReadAllBytes(sheet));
        second.Close();
    });

    [Fact]
    public Task A_declined_recovery_is_deleted() => Headless.RunAsync(async () =>
    {
        var first = Window(new FakeDialogs());
        first.Autosave = new AutosaveStore(State, int.MaxValue - 13, 1);
        AddResistor(first.Editor);
        Assert.True(await first.AutosaveAsync());
        first.Close();

        var second = Window(new FakeDialogs());
        second.Autosave = new AutosaveStore(State);
        second.ConfirmRecover = _ => Task.FromResult(false);
        Assert.False(await second.OfferRecoveryAsync());
        Assert.Empty(second.Editor.Sheet!.Components);
        Assert.Empty(second.Autosave.Pending());
        second.Close();
    });
}
