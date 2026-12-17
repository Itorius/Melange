using Melange.Simulation.Process;

namespace Melange.Simulation.Tests;

public class ProcessRunnerTests
{
    // `dotnet` is on every machine that runs these tests.
    private const string Dotnet = "dotnet";

    private static (string Exe, string[] Args) LongRunning() =>
        OperatingSystem.IsWindows() ? ("ping", ["-n", "60", "127.0.0.1"]) : ("sleep", ["60"]);

    [Fact]
    public async Task Captures_output_and_exit_code()
    {
        var lines = new List<ProcessOutput>();
        var started = 0;

        var result = await ProcessRunner.RunAsync(Dotnet, ["--version"], Path.GetTempPath(), line =>
        {
            lines.Add(line);
            return ValueTask.CompletedTask;
        }, onStarted: pid => started = pid, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut);
        Assert.False(result.Cancelled);
        Assert.Equal(result.ProcessId, started);
        Assert.Contains(lines, l => !l.IsError && char.IsAsciiDigit(l.Text.FirstOrDefault()));
    }

    [Fact]
    public async Task Reports_a_failing_exit_code()
    {
        var result = await ProcessRunner.RunAsync(Dotnet, ["--no-such-option-xyz"], Path.GetTempPath(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotEqual(0, result.ExitCode);
    }

    [Fact]
    public async Task Timeout_kills_the_process()
    {
        var (exe, args) = LongRunning();

        var result = await ProcessRunner.RunAsync(exe, args, Path.GetTempPath(), timeout: TimeSpan.FromMilliseconds(500), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.TimedOut);
        Assert.Null(result.ExitCode);
        Assert.True(result.Duration < TimeSpan.FromSeconds(30));
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(result.ProcessId));
    }

    [Fact]
    public async Task Huge_timeout_means_no_limit_and_negative_is_rejected()
    {
        var result = await ProcessRunner.RunAsync(Dotnet, ["--version"], Path.GetTempPath(), timeout: TimeSpan.FromDays(30), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ProcessRunner.RunAsync(Dotnet, ["--version"], Path.GetTempPath(), timeout: TimeSpan.FromSeconds(-5), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cancellation_kills_the_process()
    {
        var (exe, args) = LongRunning();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var result = await ProcessRunner.RunAsync(exe, args, Path.GetTempPath(), cancellationToken: cancel.Token);

        Assert.True(result.Cancelled);
        Assert.False(result.TimedOut);
        Assert.True(result.Duration < TimeSpan.FromSeconds(30));
    }
}
