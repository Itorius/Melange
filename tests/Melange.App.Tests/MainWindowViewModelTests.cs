using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.Application;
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
        var plot = Assert.Single(vm.Plots);
        Assert.Equal(AnalysisKind.Transient, plot.Kind);
        Assert.True(plot.Points > 0);
        Assert.Equal(0, vm.Dataset.DataReads);
    }

    [Fact]
    public async Task Stepped_results_report_their_steps()
    {
        using var vm = NewViewModel();

        await vm.OpenAsync(Fixtures.LTspice("stepped.raw"));

        Assert.Contains("steps", Assert.Single(vm.Plots).Description, StringComparison.Ordinal);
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
        Assert.Equal(AnalysisKind.Ac, Assert.Single(vm.Plots).Kind);
    }

    private MainWindowViewModel NewViewModel() => new(_services.GetRequiredService<SimulatorRegistry>(), new FakeDialogs());

    private sealed class FakeDialogs : IFileDialogs
    {
        public string? Next { get; set; }

        public Task<string?> PickResultFileAsync() => Task.FromResult(Next);
    }
}
