using Melange.Analysis;
using Melange.Core.Units;
using Melange.Schematic.Editing;

namespace Melange.Application.Tests;

public sealed class DocumentSessionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Edits_undo_and_mark_the_session_dirty()
    {
        var (session, r1) = RcProject.Create(_folder);
        var changes = 0;
        session.Changed += (_, _) => changes++;
        Assert.False(session.IsDirty);

        session.Execute(new SetProperty(session.Schematic.Sheets[0].Id, r1.Id, "value", "2k"));

        Assert.True(session.IsDirty);
        Assert.Equal("2k", session.Schematic.Sheets[0].Get<Melange.Schematic.ComponentInstance>(r1.Id).Properties["value"]);
        Assert.True(session.Undo());
        Assert.Equal("1k", session.Schematic.Sheets[0].Get<Melange.Schematic.ComponentInstance>(r1.Id).Properties["value"]);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Saved_project_opens_again()
    {
        var (session, r1) = RcProject.Create(_folder);
        session.UpsertProfile(new SimulationProfile("Bode", new Ac(AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e6))));
        session.Save();

        var (opened, diagnostics) = DocumentSession.Open(session.Path!);

        Assert.Empty(diagnostics);
        Assert.Equal(["Transient", "Bode"], opened!.Profiles.Select(p => p.Name));
        Assert.NotNull(opened.Schematic.Sheets[0].Find(r1.Id));
        Assert.Equal(_folder, opened.Folder);
    }

    [Fact]
    public void Upsert_replaces_a_profile_by_name()
    {
        var (session, _) = RcProject.Create(_folder);

        session.UpsertProfile(new SimulationProfile("TRANSIENT", new Tran(new Time(1e-3))));

        var profile = Assert.Single(session.Profiles);
        Assert.Equal(1e-3, ((Tran)profile.Analysis).Stop.Value);
    }

    [Fact]
    public void Save_raises_changed_and_clears_dirty()
    {
        var (session, r1) = RcProject.Create(_folder);
        session.Execute(new SetProperty(session.Schematic.Sheets[0].Id, r1.Id, "value", "3k"));
        var events = new List<ProjectChangedEventArgs>();
        session.Changed += (_, e) => events.Add(e);

        session.Save();

        Assert.False(session.IsDirty);
        Assert.Single(events);
    }

    [Fact]
    public void Concurrent_changes_are_reported_in_order()
    {
        var (session, r1) = RcProject.Create(_folder);
        var sheet = session.Schematic.Sheets[0].Id;
        var seen = new List<ProjectChangedEventArgs>();
        session.Changed += (_, e) =>
        {
            lock (seen)
            {
                seen.Add(e);
            }
        };

        Parallel.For(0, 50, i => session.Execute(new SetProperty(sheet, r1.Id, $"p{i}", "1")));

        // Each event starts where the previous one ended.
        Assert.Equal(50, seen.Count);
        for (var i = 1; i < seen.Count; i++)
        {
            Assert.Same(seen[i - 1].After, seen[i].Before);
        }
    }

    [Fact]
    public void Open_reports_a_missing_project()
    {
        var (session, diagnostics) = DocumentSession.Open(Path.Combine(_folder, "missing.mproj"));

        Assert.Null(session);
        Assert.NotEmpty(diagnostics);
    }

    [Fact]
    public void Edits_from_several_threads_are_applied_one_at_a_time()
    {
        var (session, r1) = RcProject.Create(_folder);
        var sheet = session.Schematic.Sheets[0].Id;

        Parallel.For(0, 50, i => session.Execute(new SetProperty(sheet, r1.Id, $"p{i}", "1")));

        Assert.Equal(51, session.Schematic.Sheets[0].Get<Melange.Schematic.ComponentInstance>(r1.Id).Properties.Count);
    }
}
