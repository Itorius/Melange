using System.Diagnostics;
using System.Threading.Channels;

namespace Melange.Simulation.Process;

/// <summary>A line written by the process.</summary>
public sealed record ProcessOutput(string Text, bool IsError);

/// <summary>How a process run ended.</summary>
public sealed record ProcessResult(int? ExitCode, bool TimedOut, bool Cancelled, TimeSpan Duration, int ProcessId);

/// <summary>
/// Runs one simulator process (docs/architecture/05-simulators.md, "Process transport"): working
/// directory, captured output, timeout, and cancellation that kills the whole process tree. On
/// Windows the process is put in a Job Object with kill-on-close right after it starts, so it and
/// anything it starts afterwards cannot outlive Melange. (A child started in the moment before the
/// process joins the job would escape; closing that gap needs a suspended start, which is not done.)
/// </summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        Func<ProcessOutput, ValueTask>? onOutput = null,
        TimeSpan? timeout = null,
        Action<int>? onStarted = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        if (timeout is { } requested && requested < TimeSpan.Zero && requested != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "A timeout must not be negative.");
        }

        // Timeouts beyond what a timer can hold (about 24.8 days) mean no limit.
        var limit = timeout is { } t && t != Timeout.InfiniteTimeSpan && t.TotalMilliseconds < int.MaxValue ? t : (TimeSpan?)null;

        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        var output = Channel.CreateUnbounded<ProcessOutput>(new UnboundedChannelOptions { SingleReader = true });
        using var process = new System.Diagnostics.Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Forward(e.Data, false);
        process.ErrorDataReceived += (_, e) => Forward(e.Data, true);

        void Forward(string? line, bool isError)
        {
            if (line is not null)
            {
                output.Writer.TryWrite(new ProcessOutput(line, isError));
            }
        }

        var stopwatch = Stopwatch.StartNew();
        process.Start();
        using var job = OperatingSystem.IsWindows() ? WindowsJob.TryCreateFor(process) : null;
        onStarted?.Invoke(process.Id);
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutSource = limit is { } l ? new CancellationTokenSource(l) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);

        var pump = Task.Run(async () =>
        {
            await foreach (var line in output.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                if (onOutput is not null)
                {
                    await onOutput(line).ConfigureAwait(false);
                }
            }
        }, CancellationToken.None);

        var stopped = false;
        try
        {
            // Also waits for the output streams to close.
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!process.HasExited)
        {
            stopped = true;
            Kill(process);

            // Bounded: a leftover child holding the output pipes must not hang the run.
            using var grace = new CancellationTokenSource(KillGracePeriod);
            try
            {
                await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        catch (OperationCanceledException)
        {
            // It exited just as the token fired: keep its real exit code.
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        output.Writer.TryComplete();
        await pump.ConfigureAwait(false);

        var timedOut = stopped && timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
        return new ProcessResult(stopped ? null : process.ExitCode, timedOut, stopped && !timedOut, stopwatch.Elapsed, process.Id);
    }

    private static readonly TimeSpan KillGracePeriod = TimeSpan.FromSeconds(5);

    private static void Kill(System.Diagnostics.Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException or NotSupportedException)
        {
            // Already exited, exiting, or a child could not be killed: the result still reports the stop.
        }
    }
}
