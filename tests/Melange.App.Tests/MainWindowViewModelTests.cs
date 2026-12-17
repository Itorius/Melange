using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.Application;
using Melange.Application.Settings;
using Melange.Results;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App.Tests;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly ServiceProvider _services = App.ConfigureServices();

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task Opening_a_raw_file_lists_its_plots()
    {
        using var vm = NewViewModel();

        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));

        Assert.Null(vm.ErrorMessage);
        Assert.NotNull(vm.Dataset);
        Assert.Equal("tran.raw - Melange", vm.Title);
        var plot = Assert.Single(vm.PlotViews);
        Assert.Same(plot, vm.SelectedPlot);
        Assert.Equal(AnalysisKind.Transient, plot.Plot.Kind);
        Assert.False(vm.HasSeveralPlots);
    }

    [Fact]
    public async Task A_file_that_is_not_a_result_shows_an_error_and_keeps_the_open_one()
    {
        using var vm = NewViewModel();
        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        var open = vm.Dataset;

        await vm.OpenAsync(Fixtures.LTspice("tran.net"));

        Assert.NotNull(vm.ErrorMessage);
        Assert.Contains("tran.net", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Same(open, vm.Dataset);

        vm.DismissErrorCommand.Execute(null);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task A_missing_file_shows_an_error()
    {
        using var vm = NewViewModel();

        await vm.OpenAsync(Path.Combine(Path.GetTempPath(), "melange-does-not-exist.raw"));

        Assert.NotNull(vm.ErrorMessage);
        Assert.Null(vm.Dataset);
        Assert.Equal("Melange", vm.Title);
    }

    [Fact]
    public async Task The_open_command_uses_the_picked_file_and_ignores_cancel()
    {
        var dialogs = new FakeDialogs();
        using var vm = new MainWindowViewModel(_services.GetRequiredService<SimulatorRegistry>(), dialogs);

        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Null(vm.Dataset);
        Assert.Null(vm.ErrorMessage);

        dialogs.Next = Fixtures.LTspice("ac.raw");
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal(AnalysisKind.Ac, Assert.Single(vm.PlotViews).Plot.Kind);
    }

    private MainWindowViewModel NewViewModel() => new(_services.GetRequiredService<SimulatorRegistry>(), new FakeDialogs());

    private sealed class FakeDialogs : IFileDialogs
    {
        public string? Next { get; set; }

        public Task<string?> PickResultFileAsync() => Task.FromResult(Next);
    }

    [Fact]
    public async Task An_opened_file_becomes_the_most_recent_file()
    {
        using var settings = new TempSettings();
        using var vm = new MainWindowViewModel(_services.GetRequiredService<SimulatorRegistry>(), new NoDialogs(), settings.Service);

        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        await vm.OpenAsync(Fixtures.LTspice("ac.raw"));

        Assert.Equal([Path.GetFullPath(Fixtures.LTspice("ac.raw")), Path.GetFullPath(Fixtures.LTspice("tran.raw"))], vm.RecentFiles);
        Assert.True(vm.HasRecentFiles);
        Assert.Equal(vm.RecentFiles, settings.Reload().RecentFiles);
    }

    [Fact]
    public async Task A_recent_file_that_is_gone_is_removed()
    {
        using var settings = new TempSettings();
        var gone = Path.Combine(settings.Folder, "gone.raw");
        settings.Service.Update(s => s.AddRecentFile(gone));
        using var vm = new MainWindowViewModel(_services.GetRequiredService<SimulatorRegistry>(), new NoDialogs(), settings.Service);
        Assert.Single(vm.RecentFiles);

        await vm.OpenRecentCommand.ExecuteAsync(gone);

        Assert.NotNull(vm.ErrorMessage);
        Assert.Empty(vm.RecentFiles);
        Assert.Empty(settings.Reload().RecentFiles);
    }

    [Fact]
    public void A_damaged_settings_file_is_reported()
    {
        using var settings = new TempSettings("{ broken");
        using var vm = new MainWindowViewModel(_services.GetRequiredService<SimulatorRegistry>(), new NoDialogs(), settings.Service);

        Assert.Contains("damaged", vm.ErrorMessage, StringComparison.Ordinal);
    }

    private sealed class NoDialogs : IFileDialogs
    {
        public Task<string?> PickResultFileAsync() => Task.FromResult<string?>(null);
    }

    /// <summary>A settings file in a temporary folder.</summary>
    private sealed class TempSettings : IDisposable
    {
        public TempSettings(string? content = null)
        {
            Folder = Directory.CreateTempSubdirectory("melange-app-settings-").FullName;
            var path = Path.Combine(Folder, SettingsStore.FileName);
            if (content is not null)
            {
                File.WriteAllText(path, content);
            }

            Store = new SettingsStore(path);
            Service = new SettingsService(Store);
        }

        public string Folder { get; }

        public SettingsStore Store { get; }

        public SettingsService Service { get; }

        public UserSettings Reload() => Store.Load().Settings;

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
