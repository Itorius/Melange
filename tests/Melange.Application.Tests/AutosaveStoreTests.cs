using Melange.Application.Autosave;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.Application.Tests;

public sealed class AutosaveStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    private string State => Path.Combine(_folder, "state");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>A store as a crashed Melange left it: its process id is not running.</summary>
    private AutosaveStore Crashed() => new(State, int.MaxValue - 7, 1);

    [Fact]
    public void A_changed_project_is_copied_and_offered_back_after_a_crash()
    {
        var (session, r1) = RcProject.Create(_folder);
        var projectFile = session.Path!;
        var original = File.ReadAllBytes(projectFile);
        var sheetFile = Directory.GetFiles(Path.Combine(_folder, "sheets")).Single();
        var originalSheet = File.ReadAllBytes(sheetFile);
        var crashed = Crashed();

        Assert.False(crashed.Save(session)); // nothing unsaved yet
        session.Execute(new SetProperty(session.Schematic.Sheets[0].Id, r1.Id, "value", "4k7"));
        Assert.True(crashed.Save(session));
        Assert.False(crashed.Save(session)); // no change since the last copy

        // The project's own files are untouched.
        Assert.Equal(original, File.ReadAllBytes(projectFile));
        Assert.Equal(originalSheet, File.ReadAllBytes(sheetFile));

        var next = new AutosaveStore(State);
        var entry = Assert.Single(next.Pending());
        Assert.Equal(projectFile, entry.OriginalPath);
        Assert.Equal("rc.mproj", entry.DisplayName);

        var (recovered, diagnostics) = next.Recover(entry);
        Assert.Empty(diagnostics);
        Assert.NotNull(recovered);
        Assert.True(recovered.IsDirty);
        Assert.Equal(projectFile, recovered.Path);
        Assert.Equal("4k7", recovered.Schematic.Sheets[0].Get<ComponentInstance>(r1.Id).Properties["value"]);
        Assert.Empty(next.Pending());

        // Saving the recovered project writes the original file.
        recovered.Save();
        Assert.Equal("4k7", DocumentSession.Open(projectFile).Session!.Schematic.Sheets[0].Get<ComponentInstance>(r1.Id).Properties["value"]);
    }

    [Fact]
    public void Copies_of_this_process_are_not_offered_and_go_when_saved()
    {
        var (session, r1) = RcProject.Create(_folder);
        var store = new AutosaveStore(State);
        session.Execute(new SetProperty(session.Schematic.Sheets[0].Id, r1.Id, "value", "2k"));

        Assert.True(store.Save(session));
        Assert.Empty(store.Pending());
        Assert.Single(Directory.GetDirectories(store.Root));

        session.Save();
        Assert.False(store.Save(session));
        Assert.Empty(Directory.GetDirectories(store.Root));
    }

    [Fact]
    public void An_untitled_project_is_recovered_untitled_and_a_discarded_copy_is_gone()
    {
        var session = DocumentSession.New(new Melange.IO.Project("Untitled") { Schematic = SchematicDocument.Empty.AddSheet(new Sheet(Melange.Core.ObjectId.NewId(), "Main")) });
        session.Execute(new AddObjects(session.Schematic.Sheets[0].Id, [new Wire(Melange.Core.ObjectId.NewId(), new(0, 0), new(64, 0))]));
        var crashed = Crashed();
        Assert.True(crashed.Save(session));

        var store = new AutosaveStore(State);
        var entry = Assert.Single(store.Pending());
        Assert.Null(entry.OriginalPath);
        Assert.Equal("Untitled", entry.DisplayName);
        Assert.Null(DocumentSession.Recover(entry.ProjectFile, entry.OriginalPath).Session!.Path);

        store.Discard(entry);
        Assert.Empty(store.Pending());
    }

    [Fact]
    public void Clearing_a_session_removes_its_copy()
    {
        var (session, r1) = RcProject.Create(_folder);
        var crashed = Crashed();
        session.Execute(new SetProperty(session.Schematic.Sheets[0].Id, r1.Id, "value", "2k"));
        crashed.Save(session);

        crashed.Clear(session);

        Assert.Empty(new AutosaveStore(State).Pending());
    }
}
