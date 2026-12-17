using Melange.Cli;

using var cancel = new CancellationTokenSource();

// First Ctrl+C stops the run cleanly; a second one ends the process the usual way.
void OnCancel(object? sender, ConsoleCancelEventArgs e)
{
    if (!cancel.IsCancellationRequested)
    {
        e.Cancel = true;
        cancel.Cancel();
        Console.Error.WriteLine("Stopping... (press Ctrl+C again to quit at once)");
    }
}

Console.CancelKeyPress += OnCancel;
try
{
    return await CliApp.RunAsync(args, Console.Out, Console.Error, cancel.Token).ConfigureAwait(false);
}
finally
{
    Console.CancelKeyPress -= OnCancel;
}
