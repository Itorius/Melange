using Melange.Analysis;
using Melange.Application.Optimization;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library;
using Melange.Results;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.Application.Tests;

public sealed class OptimizerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
    private readonly RunController _runs = new(new SimulationService(new NetlistService(ComponentCatalog.Basic)));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static OptimizationSettings Cutoff(double target, params OptimizationVariable[] variables) => new()
    {
        Variables = [.. variables],
        Goals = [new OptimizationGoal(GoalQuantity.UpperCutoff, "V(out)", GoalComparison.Equal, target)],
    };

    private DocumentSession Project(OptimizationSettings optimization, string? directive = null, string? r1 = null)
    {
        var (session, part) = RcProject.Create(_folder);
        var sheet = session.Schematic.Sheets[0].Id;
        if (directive is not null)
        {
            session.Execute(new AddObjects(sheet, [new Directive(ObjectId.NewId(), GridPoint.Origin, directive)]));
        }

        if (r1 is not null)
        {
            session.Execute(new SetProperty(sheet, part.Id, "value", r1));
        }

        session.Execute(new AddProfile(new SimulationProfile("AC", new Ac(AcSweepType.Decade, 50, new Frequency(1), new Frequency(1e8))) { Optimization = optimization }));
        return session;
    }

    private Task<OptimizationResult> Optimize(DocumentSession session, FakeBackend? backend = null, Action<OptimizationProgress>? progress = null) =>
        _runs.OptimizeAsync(session, "AC", backend ?? new FakeBackend { Results = RcSolver.Solve }, FakeBackend.Installation, onProgress: progress, cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_part_gets_the_value_that_reaches_the_cutoff_when_the_result_is_applied()
    {
        var session = Project(Cutoff(1e3, new OptimizationVariable("r1")));
        var seen = new List<OptimizationProgress>();

        var result = await Optimize(session, progress: seen.Add);

        Assert.Equal(OptimizationStatus.Reached, result.Status);
        Assert.Empty(result.Diagnostics);
        var value = Assert.Single(result.Values);
        Assert.Equal(("R1", Unit.Ohm, 1e3), (value.Name, value.Unit, value.Before));
        Assert.Equal(159.15, value.After, 1.6);
        var goal = Assert.Single(result.Goals);
        Assert.True(goal.IsMet);
        Assert.Equal(159.15, goal.Before.Value!.Value, 1.0);
        Assert.Equal(1e3, goal.After.Value!.Value, 10.0);
        Assert.Equal(result.Simulations, seen[^1].Simulations);
        Assert.Equal((0, 1), (seen[0].GoalsMet, seen[^1].GoalsMet));

        // Nothing changes until it is applied, in one undo step.
        Assert.Equal("1k", Text(session));
        session.Execute(result.Edit!);
        Assert.Equal(EngineeringNotation.FormatSpice(value.After), Text(session));
        Assert.True(session.Undo());
        Assert.Equal("1k", Text(session));

        static string Text(DocumentSession session) => session.Schematic.Sheets[0].Components.Single(c => c.Designator == "R1").Properties["value"];
    }

    [Fact]
    public async Task Its_runs_are_not_kept_or_listed()
    {
        var session = Project(Cutoff(1e3, new OptimizationVariable("R1")));
        await Optimize(session);

        Assert.Empty(RunHistory.List(_folder));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_folder, ".melange", "optimizer")));
        Assert.False(_runs.IsRunning);
        Assert.False(_runs.HasRun("AC"));
    }

    [Fact]
    public async Task A_parameter_is_changed_where_it_is_defined()
    {
        // In directives M is milli, and the rest of the text stays.
        var session = Project(Cutoff(500, new OptimizationVariable("rs")), ".param A = 2, Rs=2k ; the source\n+ B={Rs*2}", "{Rs}");

        var result = await Optimize(session);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(OptimizationStatus.Reached, result.Status);
        session.Execute(result.Edit!);
        Assert.Equal($".param A = 2, Rs={EngineeringNotation.FormatSpice(result.Values[0].After)} ; the source\n+ B={{Rs*2}}", session.Schematic.Sheets[0].Directives.Single().Text);
    }

    [Fact]
    public async Task A_parameter_of_the_sheet_gets_the_value_and_keeps_the_rest()
    {
        var session = Project(Cutoff(500, new OptimizationVariable("rs")), r1: "{Rs}");
        var sheet = session.Schematic.Sheets[0].Id;
        session.Execute(new SetSheetParameter(sheet, null, new("Rs", "2k") { Comment = "the source" }));
        session.Execute(new SetSheetParameter(sheet, null, new("Twice", "{Rs*2}")));

        var result = await Optimize(session);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(OptimizationStatus.Reached, result.Status);
        session.Execute(result.Edit!);
        var parameters = session.Schematic.Sheets[0].Parameters;
        Assert.Equal("the source", parameters[0].Comment);
        Assert.Equal(result.Values[0].After, parameters[0].Number!.Value, 1e-3 * result.Values[0].After);
        Assert.NotEqual(2000, parameters[0].Number);
        Assert.Equal(new("Twice", "{Rs*2}"), parameters[1]);
    }

    [Fact]
    public async Task Sweeps_and_tolerances_are_left_out_but_a_swept_parameter_keeps_a_value()
    {
        var session = Project(Cutoff(500, new OptimizationVariable("C1")), r1: "{Rs}");
        var profile = session.FindProfile("AC")!;
        session.Execute(new UpdateProfile("AC", profile with { Sweeps = [ParameterSweep.List(SweepTargetKind.Parameter, "Rs", [2e3, 5e3])] }));

        var result = await Optimize(session);

        Assert.Equal(OptimizationStatus.Reached, result.Status);
        Assert.Equal(1 / (2 * Math.PI * 2e3 * 500), result.Values[0].After, 2e-9);
    }

    [Fact]
    public async Task Preferred_values_are_written_as_they_are_sold()
    {
        var session = Project(Cutoff(1e3, new OptimizationVariable("R1", Values: PreferredValues.E24), new OptimizationVariable("C1", 10e-9, 10e-6, PreferredValues.E12)));

        var result = await Optimize(session);

        Assert.Equal(OptimizationStatus.Reached, result.Status);
        Assert.Contains(result.Values[0].After, PreferredSeries.Between(PreferredValues.E24, 100, 10e3));
        Assert.Contains(result.Values[1].After, PreferredSeries.Between(PreferredValues.E12, 10e-9, 10e-6));
    }

    [Fact]
    public async Task Values_the_simulator_gives_up_on_do_not_spoil_the_others()
    {
        // A run fails as a whole when one of its sets does, here every set with more than 2k.
        var backend = new FakeBackend
        {
            Results = files => RcSolver.Solve(files) is var plot && plot.Steps.Any(s => plot.Vectors[0].GetComplex(s.Start + 100).Magnitude < 0.62) ? throw new RawFormatException("time step too small") : plot,
        };
        var session = Project(Cutoff(200, new OptimizationVariable("R1", 10, 100e3)));

        var result = await Optimize(session, backend);

        Assert.Equal(OptimizationStatus.Reached, result.Status);
    }

    [Fact]
    public async Task A_circuit_that_does_not_simulate_says_why()
    {
        var result = await Optimize(Project(Cutoff(1e3, new OptimizationVariable("R1"))), new FakeBackend { ErrorLine = 2 });

        Assert.Equal(OptimizationStatus.Failed, result.Status);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Unknown parameter", StringComparison.Ordinal));
        Assert.Null(result.Edit);
    }

    [Theory]
    [InlineData("R9", null, "no part or parameter named R9")]
    [InlineData("V1", null, "is not a number")]
    [InlineData("Rx", ".param Rx={2*Ry} Ry=1k", "worked out from an expression")]
    [InlineData("R1", ".step param Ry 1 2 1", "cannot be combined with a .step")]
    public async Task What_cannot_be_changed_is_an_error(string name, string? directive, string message)
    {
        var result = await Optimize(Project(Cutoff(1e3, new OptimizationVariable(name)), directive));

        Assert.Equal(OptimizationStatus.Failed, result.Status);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unknown_signal_is_an_error()
    {
        var settings = Cutoff(1e3, new OptimizationVariable("R1"));
        var result = await Optimize(Project(settings with { Goals = [settings.Goals[0] with { Of = "V(nowhere)" }] }));

        Assert.Equal(OptimizationStatus.Failed, result.Status);
        Assert.Contains("nowhere", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_keeps_the_best_until_then()
    {
        var session = Project(Cutoff(1e3, new OptimizationVariable("R1")));

        var result = await Optimize(session, progress: p =>
        {
            if (p.Simulations > 5)
            {
                Assert.True(_runs.Cancel());
            }
        });

        Assert.Equal(OptimizationStatus.Cancelled, result.Status);
        Assert.NotEqual(1e3, result.Values[0].After);
        Assert.NotNull(result.Edit);
        Assert.False(_runs.IsRunning);
    }

    [Fact]
    public void Problems_with_the_settings_are_told_without_a_run()
    {
        var tran = new SimulationProfile("T", new Tran(new Time(1e-3)));
        Assert.Equal(2, new OptimizationSettings().Validate(tran).Count);

        var settings = new OptimizationSettings
        {
            Variables = [new("R1", 10, 5), new("r1")],
            Goals =
            [
                new(GoalQuantity.UpperCutoff, "V(out)", GoalComparison.Equal, -1),
                new(GoalQuantity.Measurement, "peak", GoalComparison.AtMost, 1),
                new(GoalQuantity.GainAt, "V(out)", GoalComparison.Equal, 3),
            ],
        };
        var messages = settings.Validate(tran).Select(d => d.Message).ToList();
        Assert.Contains(messages, m => m.Contains("above its smallest", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("more than once", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("need an AC analysis", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("no measurement named peak", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("must be above zero", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("needs that frequency", StringComparison.Ordinal));

        // An unfinished set-up does not keep the profile from running.
        Assert.Empty((tran with { Optimization = settings }).Validate());
    }

    [Fact]
    public void The_settings_are_saved_with_the_project()
    {
        var settings = new OptimizationSettings
        {
            Variables = [new("R1"), new("Cx", 1e-9, 1e-6, PreferredValues.E12)],
            Goals =
            [
                new(GoalQuantity.GainAt, "V(out)/V(in)", GoalComparison.AtLeast, -3) { At = 10e3 },
                new(GoalQuantity.Measurement, "peak", GoalComparison.Equal, 1.5) { Within = 0.5 },
            ],
            MaxSimulations = 50,
        };
        var session = Project(settings);
        session.Save();

        var (opened, diagnostics) = DocumentSession.Open(session.Path!);

        Assert.Empty(diagnostics);
        Assert.Equal(settings, opened!.FindProfile("AC")!.Optimization);
        Assert.Null(opened.FindProfile("Transient")!.Optimization);
        Assert.DoesNotContain("optimization", ProjectText(opened.Project with { Profiles = [opened.FindProfile("Transient")!] }), StringComparison.Ordinal);

        string ProjectText(Project project)
        {
            var file = Path.Combine(_folder, "other", "other.mproj");
            ProjectStore.Save(project, file);
            return File.ReadAllText(file);
        }
    }

    [Fact]
    public void A_renamed_part_and_net_are_followed()
    {
        var session = Project(Cutoff(1e3, new OptimizationVariable("R1")));
        var sheet = session.Schematic.Sheets[0];

        session.Execute(NameChange.For(new SetDesignator(sheet.Id, sheet.Components.Single(c => c.Designator == "R1").Id, "Rin"), session.Schematic, ComponentCatalog.Basic));
        session.Execute(NameChange.For(new RenameNet(sheet.Id, sheet.Labels.Single().Id, "filtered"), session.Schematic, ComponentCatalog.Basic));

        var optimization = session.FindProfile("AC")!.Optimization!;
        Assert.Equal("Rin", optimization.Variables[0].Name);
        Assert.Equal("V(filtered)", optimization.Goals[0].Of);
    }
}
