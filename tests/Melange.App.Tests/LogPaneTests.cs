using Avalonia.Controls;
using Avalonia.VisualTree;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Application;
using Melange.Application.Notifications;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.App.Tests;

public sealed class LogPaneTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(1023, "1,023 bytes")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(25 * 1024 * 1024, "25 MB")]
    public void Sizes_read_naturally(long bytes, string shown) =>
        Assert.Equal(shown, RunHistoryViewModel.FormatSize(bytes).Replace('\u00a0', ','));

    [Fact]
    public void Changes_are_told_in_one_line()
    {
        const string before = "* rc\nV1 in 0 1\nR1 in out 1k\nC1 out 0 1u\n.tran 5m\n.end\n";
        const string after = "* rc\nV1 in 0 1\nR1 in out 2k\nR2 out 0 10k\n.tran 10m\n.end\n";

        Assert.Equal("First run of this profile", RunHistoryViewModel.Describe(null, first: true));
        Assert.Equal("Cannot compare: a netlist is missing", RunHistoryViewModel.Describe(null, first: false));
        Assert.Equal("No changes since the run before", RunHistoryViewModel.Describe(RunHistory.Compare(before, before), first: false));
        Assert.Equal("R1 changed, R2 added, C1 removed; 1 setting changed", RunHistoryViewModel.Describe(RunHistory.Compare(before, after), first: false));
    }

    [Fact]
    public Task Output_history_changes_and_delete() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1200, Height = 760 };
        var notifications = new NotificationCenter();
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), notifications: notifications);
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend(), FakeBackend.Installation));
        window.Show();
        var (session, r1) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        var log = window.Log;
        var history = window.History;
        Assert.Equal("No runs kept", history.Total);

        await window.Run.RunCommand.ExecuteAsync(null);
        await history.RefreshAsync();
        window.Settle();

        // A run that worked shows its results, not its output.
        Assert.False(window.Workbench.IsVisible(WorkbenchIds.Log));
        window.Commands.Execute(Commands.AppCommands.ShowLog);
        window.Settle();
        Assert.Contains(log.Lines, l => l.Text == "fake simulator running");
        Assert.Contains(log.Lines, l => l.Text.StartsWith("Finished in", StringComparison.Ordinal));
        var first = Assert.Single(history.Runs);
        Assert.Equal("First run of this profile", first.Changes);
        var row = Assert.Single(window.Project.Groups.SelectMany(g => g.Children).SelectMany(p => p.Children), n => n.IsRun);
        Assert.StartsWith($"{first.SimulatorName} · ", row.Detail, StringComparison.Ordinal);
        Assert.StartsWith("1 run · ", history.Total, StringComparison.Ordinal);

        var part = window.Editor.Sheet!.Get<ComponentInstance>(r1.Id);
        window.Editor.Apply(new SetProperty(window.Editor.Sheet.Id, part.Id, "value", "2k"));
        await window.Run.RunCommand.ExecuteAsync(null);
        await history.RefreshAsync();
        window.Settle();

        Assert.Equal(2, history.Runs.Count);
        Assert.Equal("R1 changed", history.Runs[0].Changes);
        Assert.True(history.Runs[0].Record.SizeInBytes > 0);

        history.Selected = history.Runs[0];
        log.ShowingDiff = true;
        window.Settle();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "R1 changed" && t.IsEffectivelyVisible);
        using (var frame = (Avalonia.Media.Imaging.WriteableBitmap)Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)!)
        {
            Screenshots.Save(frame, "log-pane");
        }

        Assert.Contains(log.Diff, l => l.Kind == '+' && l.Text.Contains("2k", StringComparison.Ordinal));
        Assert.True(history.OpenResultsCommand.CanExecute(null));

        RunItemViewModel? asked = null;
        history.ConfirmDelete = runs =>
        {
            asked = Assert.Single(runs);
            return Task.FromResult(true);
        };
        var folder = history.Runs[0].Record.Folder;
        await history.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(folder, asked?.Record.Folder);
        Assert.False(Directory.Exists(folder));
        Assert.Single(history.Runs);
        Assert.Null(history.Selected);
        window.Close();
    });

    [Fact]
    public Task A_refused_delete_keeps_the_run() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.LocateSimulator = _ => Task.FromResult(new SimulatorChoice(new FakeBackend(), FakeBackend.Installation));
        window.Show();
        var (session, _) = RcProject.Create(_folder);
        Assert.Null(await window.OpenProjectAsync(session.Path!));
        await window.Run.RunCommand.ExecuteAsync(null);
        await window.History.RefreshAsync();

        window.History.Selected = window.History.Runs[0];
        window.History.ConfirmDelete = _ => Task.FromResult(false);
        await window.History.DeleteCommand.ExecuteAsync(null);

        Assert.Single(window.History.Runs);
        Assert.True(Directory.Exists(window.History.Runs[0].Record.Folder));
        window.Close();
    });
}
