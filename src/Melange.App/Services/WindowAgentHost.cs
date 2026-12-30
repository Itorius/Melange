using Avalonia.Threading;
using Melange.App.Views;
using Melange.Application;
using Melange.Library.Sources;
using Melange.Mcp;
using Melange.Simulation;

namespace Melange.App.Services;

/// <summary>
/// The window's project as an AI agent works on it: its edits go through the same session as the user's and show at once, and
/// its runs are the window's runs. Only the user opens projects.
/// </summary>
internal sealed class WindowAgentHost(MainWindow window, SimulatorRegistry simulators) : IAgentHost
{
    public DocumentSession? Session => window.Editor.Session;

    public LibraryCatalog Library => window.Editor.Library;

    public SimulatorRegistry Simulators => simulators;

    public RunController Runs => window.Run.Runs;

    public IReadOnlyList<string>? Projects() => null;

    public Task<DocumentSession> OpenAsync(string path, bool create, CancellationToken cancellationToken) => InvokeAsync(() =>
    {
        var session = window.Editor.Session;
        var isOpen = !create && session.Path is { } open && Path.GetFileNameWithoutExtension(open).Equals(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase);
        return isOpen ? session : throw new ToolException($"Melange has {window.Editor.ProjectName} open, and only the user can open or make another project there. Work in this one, or ask the user.");
    });

    public Task<T> InvokeAsync<T>(Func<T> action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();

    public Task<SimulatorInstallation?> LocateAsync(ISimulatorBackend backend, CancellationToken cancellationToken) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            // The window knows the place from the settings, but only for its own simulator.
            var choice = await window.LocateSimulator(cancellationToken).ConfigureAwait(true);
            return choice.Backend.Id == backend.Id
                ? choice.Installation
                : (await backend.DetectAsync(cancellationToken).ConfigureAwait(true)).FirstOrDefault();
        });

    public Task<RunResult> RunAsync(string profile, ISimulatorBackend backend, SimulatorInstallation installation, SimulationRunOptions options) =>
        Dispatcher.UIThread.InvokeAsync(() => window.Run.RunForAgentAsync(profile, backend, installation, options.Timeout));

    public Task SaveAsync() => InvokeAsync(() => window.SaveProjectAs(window.Editor.Session.Path!)
        ? true
        : throw new ToolException("The project could not be saved; Melange shows the user why."));
}
