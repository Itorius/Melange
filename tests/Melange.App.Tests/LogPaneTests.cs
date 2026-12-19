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
        Assert.Equal(shown, LogPaneViewModel.FormatSize(bytes).Replace('\u00a0', ','));

    [Fact]
    public void Changes_are_told_in_one_line()
    {
        const string before = "* rc\nV1 in 0 1\nR1 in out 1k\nC1 out 0 1u\n.tran 5m\n.end\n";
        const string after = "* rc\nV1 in 0 1\nR1 in out 2k\nR2 out 0 10k\n.tran 10m\n.end\n";

        Assert.Equal("First run of this profile", LogPaneViewModel.Describe(null, first: true));
        Assert.Equal("Cannot compare: a netlist is missing", LogPaneViewModel.Describe(null, first: false));
        Assert.Equal("No changes since the run before", LogPaneViewModel.Describe(RunHistory.Compare(before, before), first: false));
        Assert.Equal("R1 changed, R2 added, C1 removed; 1 setting changed", LogPaneViewModel.Describe(RunHistory.Compare(before, after), first: false));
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
        Assert.Equal("No runs kept", log.Total);

        await window.Run.RunCommand.ExecuteAsync(null);
        await log.RefreshAsync();
        window.Settle();

        Assert.True(window.Workbench.IsVisible(WorkbenchIds.Log));
        Assert.Contains(log.Lines, l => l.Text == "fake simulator running");
        Assert.Contains(log.Lines, l => l.Text.StartsWith("Finished in", StringComparison.Ordinal));
        var first = Assert.Single(log.Runs);
        Assert.Equal("First run of this profile", first.Changes);
        Assert.StartsWith("1 run · ", log.Total, StringComparison.Ordinal);

        var part = window.Editor.Sheet!.Get<ComponentInstance>(r1.Id);
        window.Editor.Apply(new SetProperty(window.Editor.Sheet.Id, part.Id, "value", "2k"));
        await window.Run.RunCommand.ExecuteAsync(null);
        await log.RefreshAsync();
        window.Settle();

        Assert.Equal(2, log.Runs.Count);
        Assert.Equal("R1 changed", log.Runs[0].Changes);
        Assert.True(log.Runs[0].Record.SizeInBytes > 0);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "R1 changed" && t.IsEffectivelyVisible);

        log.SelectedRun = log.Runs[0];
        log.ShowingDiff = true;
        window.Settle();
        using (var frame = (Avalonia.Media.Imaging.WriteableBitmap)Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)!)
        {
            Screenshots.Save(frame, "log-pane");
        }

        Assert.Contains(log.Diff, l => l.Kind == '+' && l.Text.Contains("2k", StringComparison.Ordinal));
        Assert.True(log.OpenResultsCommand.CanExecute(null));

        RunItemViewModel? asked = null;
        log.ConfirmDelete = run =>
        {
            asked = run;
            return Task.FromResult(true);
        };
        var folder = log.Runs[0].Record.Folder;
        await log.DeleteRunCommand.ExecuteAsync(null);

        Assert.Equal(folder, asked?.Record.Folder);
        Assert.False(Directory.Exists(folder));
        Assert.Single(log.Runs);
        Assert.Null(log.SelectedRun);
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
        await window.Log.RefreshAsync();

        window.Log.SelectedRun = window.Log.Runs[0];
        window.Log.ConfirmDelete = _ => Task.FromResult(false);
        await window.Log.DeleteRunCommand.ExecuteAsync(null);

        Assert.Single(window.Log.Runs);
        Assert.True(Directory.Exists(window.Log.Runs[0].Record.Folder));
        window.Close();
    });
}
