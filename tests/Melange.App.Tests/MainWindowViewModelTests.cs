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

    private readonly List<Dataset> _opened = [];

    public void Dispose()
    {
        _opened.ForEach(d => d.Dispose());
        _services.Dispose();
    }

    [Fact]
    public async Task Opening_a_raw_file_hands_over_its_results()
    {
        var vm = NewViewModel();

        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));

        Assert.Null(vm.ErrorMessage);
        var dataset = Assert.Single(_opened);
        Assert.Equal(AnalysisKind.Transient, Assert.Single(dataset.Plots).Kind);
    }

    [Fact]
    public async Task An_ngspice_raw_file_opens_without_a_project()
    {
        var vm = NewViewModel();

        await vm.OpenAsync(Fixtures.Ngspice("tran.raw"));

        Assert.Null(vm.ErrorMessage);
        var plot = Assert.Single(Assert.Single(_opened).Plots);
        Assert.Equal(AnalysisKind.Transient, plot.Kind);
        Assert.Contains(plot.Vectors, v => v.Name == "V(out)");
    }

    [Fact]
    public async Task A_file_that_is_not_a_result_shows_an_error_and_keeps_the_open_one()
    {
        var vm = NewViewModel();
        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));

        await vm.OpenAsync(Fixtures.LTspice("tran.net"));

        Assert.NotNull(vm.ErrorMessage);
        Assert.Contains("tran.net", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(_opened);

        vm.DismissErrorCommand.Execute(null);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task A_missing_file_shows_an_error()
    {
        var vm = NewViewModel();

        await vm.OpenAsync(Path.Combine(Path.GetTempPath(), "melange-does-not-exist.raw"));

        Assert.NotNull(vm.ErrorMessage);
        Assert.Empty(_opened);
        Assert.Equal("Melange", vm.Title);
    }

    [Fact]
    public async Task The_open_command_uses_the_picked_file_and_ignores_cancel()
    {
        var dialogs = new FakeDialogs();
        var vm = new MainWindowViewModel(_services.GetRequiredService<SimulatorRegistry>(), dialogs) { ResultsOpener = _opened.Add };

        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Empty(_opened);
        Assert.Null(vm.ErrorMessage);

        dialogs.Next = Fixtures.LTspice("ac.raw");
        await vm.OpenCommand.ExecuteAsync(null);
        Assert.Equal(AnalysisKind.Ac, Assert.Single(Assert.Single(_opened).Plots).Kind);
    }

    private MainWindowViewModel NewViewModel() => new(_services.GetRequiredService<SimulatorRegistry>(), new FakeDialogs()) { ResultsOpener = _opened.Add };

    private sealed class FakeDialogs : IFileDialogs
    {
        public string? Next { get; set; }

        public Task<string?> PickResultFileAsync() => Task.FromResult(Next);
    }

    [Fact]
    public async Task An_opened_file_becomes_the_most_recent_file()
    {
        using var settings = new TempSettings();
        var vm = new MainWindowViewModel(_services.GetRequiredService<SimulatorRegistry>(), new NoDialogs(), settings.Service);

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
        var vm = new MainWindowViewModel(_services.GetRequiredService<SimulatorRegistry>(), new NoDialogs(), settings.Service);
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
        var vm = new MainWindowViewModel(_services.GetRequiredService<SimulatorRegistry>(), new NoDialogs(), settings.Service);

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
