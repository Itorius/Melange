using Melange.Analysis;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.IO;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.Application.Tests;

public sealed class ProfileEditTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static SimulationProfile Bode => new("Bode", new Ac(AcSweepType.Decade, 100, new Frequency(1), new Frequency(1e6)));

    [Fact]
    public void Profile_changes_are_undo_steps_like_schematic_edits()
    {
        var (session, r1) = RcProject.Create(_folder);
        var sheet = session.Schematic.Sheets[0].Id;

        session.Execute(new AddProfile(Bode));
        session.Execute(new SetProperty(sheet, r1.Id, "value", "2k"));
        session.Execute(new UpdateProfile("Bode", Bode with { Name = "Loop gain" }));
        session.Execute(new RemoveProfile("Transient"));

        Assert.Equal(["Loop gain"], session.Profiles.Select(p => p.Name));
        Assert.Equal("Delete profile Transient", session.UndoLabel);
        Assert.True(session.IsDirty);

        Assert.True(session.Undo());
        Assert.True(session.Undo());
        Assert.Equal(["Transient", "Bode"], session.Profiles.Select(p => p.Name));
        Assert.True(session.Undo());
        Assert.Equal("1k", session.Schematic.Sheets[0].Get<ComponentInstance>(r1.Id).Properties["value"]);
        Assert.True(session.Undo());
        Assert.Equal(["Transient"], session.Profiles.Select(p => p.Name));
        Assert.True(session.Redo());
        Assert.Equal(["Transient", "Bode"], session.Profiles.Select(p => p.Name));
    }

    [Fact]
    public void Typing_into_a_profile_is_one_undo_step_but_a_rename_is_its_own()
    {
        var (session, _) = RcProject.Create(_folder);
        var tran = session.FindProfile("Transient")!;

        session.Execute(new UpdateProfile("Transient", tran with { Analysis = new Tran(new Time(1e-3)) }), mergeWithPrevious: true);
        session.Execute(new UpdateProfile("Transient", tran with { Analysis = new Tran(new Time(10e-3)) }), mergeWithPrevious: true);
        session.Execute(new UpdateProfile("Transient", tran with { Name = "Startup", Analysis = new Tran(new Time(10e-3)) }), mergeWithPrevious: true);

        Assert.True(session.Undo());
        Assert.Equal(new Tran(new Time(10e-3)), session.FindProfile("Transient")!.Analysis);
        Assert.True(session.Undo());
        Assert.Equal(tran, session.FindProfile("Transient"));
        Assert.False(session.Undo());
    }

    [Theory]
    [InlineData("transient")]
    [InlineData(" ")]
    public void Names_must_be_given_and_unique_ignoring_case(string name)
    {
        var (session, _) = RcProject.Create(_folder);
        var before = session.Project;

        Assert.Throws<EditException>(() => session.Execute(new AddProfile(Bode with { Name = name })));
        Assert.Throws<EditException>(() => session.Execute(new RemoveProfile("Nope")));
        Assert.Same(before, session.Project);
    }

    [Fact]
    public void Duplicates_get_a_free_name_after_the_original()
    {
        var (session, _) = RcProject.Create(_folder);
        session.Execute(new AddProfile(Bode));
        var state = new ProjectState(session.Schematic, session.Project.Profiles);

        session.Execute(new DuplicateProfile("Transient", DuplicateProfile.FreeName(state, "Transient")));
        session.Execute(new DuplicateProfile("Transient", DuplicateProfile.FreeName(new ProjectState(session.Schematic, session.Project.Profiles), "Transient")));

        Assert.Equal(["Transient", "Transient copy 2", "Transient copy", "Bode"], session.Profiles.Select(p => p.Name));
        Assert.Equal(session.FindProfile("Transient")!.Analysis, session.FindProfile("Transient copy")!.Analysis);
    }

    [Fact]
    public void The_active_profile_follows_renames_and_falls_back_to_the_first_and_is_saved()
    {
        var (session, _) = RcProject.Create(_folder);
        session.Execute(new AddProfile(Bode));
        Assert.Equal("Transient", session.ActiveProfile!.Name);

        session.SetActiveProfile("bode");
        Assert.Equal("Bode", session.ActiveProfile!.Name);
        session.Execute(new UpdateProfile("Bode", Bode with { Name = "Loop gain" }));
        Assert.Equal("Loop gain", session.ActiveProfile!.Name);

        session.Save();
        var (reopened, _) = DocumentSession.Open(session.Path!);
        Assert.Equal("Loop gain", reopened!.ActiveProfile!.Name);

        session.Execute(new RemoveProfile("Loop gain"));
        Assert.Equal("Transient", session.ActiveProfile!.Name);
        Assert.Throws<EditException>(() => session.SetActiveProfile("Nope"));
    }

    [Fact]
    public void Plot_layouts_are_saved_follow_renames_and_go_with_their_profile()
    {
        var (session, _) = RcProject.Create(_folder);
        session.Execute(new AddProfile(Bode));
        var layout = new PlotLayout("AC Analysis", ["V(out)", "I(R1)"], XLogarithmic: true);

        session.SetPlotLayout("bode", layout);
        Assert.True(session.IsDirty);
        Assert.Equal(layout, session.PlotLayoutOf("Bode"));
        Assert.Null(session.PlotLayoutOf("Transient"));

        session.Save();
        var (reopened, _) = DocumentSession.Open(session.Path!);
        Assert.Equal(layout, reopened!.PlotLayoutOf("Bode"));

        session.Execute(new UpdateProfile("Bode", Bode with { Name = "Loop gain" }));
        Assert.Equal(layout, session.PlotLayoutOf("Loop gain"));
        session.Execute(new RemoveProfile("Loop gain"));
        Assert.Null(session.PlotLayoutOf("Loop gain"));
        session.Save();
        Assert.DoesNotContain("Loop gain", File.ReadAllText(session.Path!), StringComparison.Ordinal);
        session.Undo();
        Assert.Equal(layout, session.PlotLayoutOf("Loop gain"));
    }

    [Fact]
    public void An_analysis_directive_moves_into_a_profile_in_one_undo_step()
    {
        var (session, _) = RcProject.Create(_folder);
        var sheet = session.Schematic.Sheets[0].Id;
        var mixed = new Directive(ObjectId.NewId(), new GridPoint(0, 300), ".param R=1k\n.ac dec 10 1 1Meg");
        var alone = new Directive(ObjectId.NewId(), new GridPoint(0, 400), ".tran 0 2m 0 1u");
        session.Execute(new AddObjects(sheet, [mixed, alone]));
        Assert.True(DirectiveToProfile.CanConvert(mixed));

        session.Execute(new DirectiveToProfile(mixed.Id, "AC"));
        session.Execute(new DirectiveToProfile(alone.Id, "Transient"));

        Assert.Equal(".param R=1k", session.Schematic.Sheets[0].Get<Directive>(mixed.Id).Text);
        Assert.Null(session.Schematic.Sheets[0].Find(alone.Id));
        Assert.Equal(new Ac(AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e6)), session.FindProfile("AC")!.Analysis);
        Assert.Equal(new Tran(new Time(2e-3), MaxStep: new Time(1e-6)), session.FindProfile("Transient")!.Analysis);

        Assert.True(session.Undo());
        Assert.NotNull(session.Schematic.Sheets[0].Find(alone.Id));
        Assert.Equal(new Tran(new Time(5e-3)), session.FindProfile("Transient")!.Analysis);
    }

    [Fact]
    public void A_nested_DC_sweep_moves_to_a_profile_with_its_outer_source_as_a_sweep()
    {
        var (session, _) = RcProject.Create(_folder);
        var directive = new Directive(ObjectId.NewId(), new GridPoint(0, 300), ".dc V1 0 5 1 I1 0 2m 1m");
        var again = new Directive(ObjectId.NewId(), new GridPoint(0, 400), ".dc V1 0 5 1 I1 0 4m 1m");
        session.Execute(new AddObjects(session.Schematic.Sheets[0].Id, [directive, again]));

        Assert.True(DirectiveToProfile.CanConvert(directive));
        session.Execute(new DirectiveToProfile(directive.Id, "DC sweep"));

        Assert.Equal(new DcSweep("V1", 0, 5, 1), session.FindProfile("DC sweep")!.Analysis);
        Assert.Equal([ParameterSweep.Linear(SweepTargetKind.Source, "I1", 0, 2e-3, 1e-3)], session.FindProfile("DC sweep")!.Sweeps);

        session.Execute(new DirectiveToProfile(again.Id, "DC sweep"));
        Assert.Equal([ParameterSweep.Linear(SweepTargetKind.Source, "I1", 0, 4e-3, 1e-3)], session.FindProfile("DC sweep")!.Sweeps);
    }

    [Theory]
    [InlineData(".param R=1k")]
    [InlineData(".tran 1m\n.ac dec 10 1 1k")]
    [InlineData(".tran 0 1m 0 1u steady")]
    public void Directives_without_exactly_one_readable_analysis_are_refused(string text)
    {
        var (session, _) = RcProject.Create(_folder);
        var directive = new Directive(ObjectId.NewId(), new GridPoint(0, 300), text);
        session.Execute(new AddObjects(session.Schematic.Sheets[0].Id, [directive]));

        Assert.False(DirectiveToProfile.CanConvert(directive));
        Assert.Throws<EditException>(() => session.Execute(new DirectiveToProfile(directive.Id, "Transient")));
    }
}
