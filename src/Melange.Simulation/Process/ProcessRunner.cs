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
/// Windows the process is put in a Job Object with kill-on-close, so it cannot outlive Melange.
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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(arguments);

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

        using var timeoutSource = timeout is { } t ? new CancellationTokenSource(t) : new CancellationTokenSource();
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
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            stopped = true;
            Kill(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        // WaitForExit without a timeout also waits for the output streams to end.
        process.WaitForExit();
        output.Writer.TryComplete();
        await pump.ConfigureAwait(false);

        var timedOut = stopped && timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
        return new ProcessResult(stopped ? null : process.ExitCode, timedOut, stopped && !timedOut, stopwatch.Elapsed, process.Id);
    }

    private static void Kill(System.Diagnostics.Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }
}
