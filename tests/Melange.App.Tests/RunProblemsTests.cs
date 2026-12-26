using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.Analysis;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

public sealed class RunProblemsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static MainWindow Window(FakeBackend backend)
    {
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: new NotificationCenter());
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(backend, FakeBackend.Installation));
        window.Show();
        return window;
    }

    [Fact]
    public Task A_simulator_error_on_R1_selects_R1_from_the_Problems_pane() => Headless.RunAsync(async () =>
    {
        // R1 is the third netlist line: the title, C1, then R1 (elements are in designator order).
        var window = Window(new FakeBackend { ErrorLine = 3 });
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));

        await window.Run.RunCommand.ExecuteAsync(null);
        window.Settle();

        Assert.True(window.Workbench.IsVisible(WorkbenchIds.Problems));
        var problem = Assert.Single(window.Problems.Items, i => i.Code == "fake.error");
        Assert.Equal("Simulator", problem.Source);
        Assert.Equal([r1.Id], problem.Objects);
        Assert.True(window.Editor.ProblemMarks[r1.Id].IsError);
        Assert.Contains(problem.Message, window.Editor.ProblemMarks[r1.Id].Messages);

        var list = window.GetVisualDescendants().OfType<ProblemsPane>().Single(p => p.IsEffectivelyVisible).FindControl<ListBox>("ProblemList")!;
        list.SelectedItem = problem;
        window.Settle();
        Assert.Equal([r1.Id], window.Editor.Selection);

        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "run-error-on-part");
        }

        // The next run starts clean.
        window.Run.RunCommand.Execute(null);
        Assert.Empty(window.Editor.RunDiagnostics);
        await window.Run.LastRun!;
        window.Close();
    });

    [Fact]
    public Task An_analysis_on_the_sheet_moves_to_a_profile() => Headless.RunAsync(() =>
    {
        var window = Window(new FakeBackend());
        var editor = window.Editor;
        var directive = new Directive(ObjectId.NewId(), new GridPoint(0, 200), ".tran 0 20m\n.param R=1k");
        editor.Apply(new AddObjects(editor.Sheet!.Id, [directive]));
        window.Settle();

        var problem = Assert.Single(window.Problems.Items, i => i.Code == ProblemsViewModel.AnalysisOnSheetCode);
        Assert.Equal([directive.Id], problem.Objects);
        Assert.True(problem.HasFix);

        problem.Fix!.Execute(null);

        var profile = Assert.Single(editor.Session.Project.Profiles);
        Assert.Equal("Transient", profile.Name);
        Assert.Equal(20e-3, Assert.IsType<Tran>(profile.Analysis).Stop.Value, 12);
        Assert.Equal(".param R=1k", editor.Sheet!.Get<Directive>(directive.Id).Text);
        Assert.Equal("Transient", editor.Session.ActiveProfile?.Name);
        Assert.DoesNotContain(window.Problems.Items, i => i.Code == ProblemsViewModel.AnalysisOnSheetCode);

        editor.Undo();
        Assert.Empty(editor.Session.Project.Profiles);
        Assert.Contains(window.Problems.Items, i => i.Code == ProblemsViewModel.AnalysisOnSheetCode);
        window.Close();
    });
}
