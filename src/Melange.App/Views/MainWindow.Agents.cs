using Avalonia.Input.Platform;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.Application;
using Melange.Mcp;

namespace Melange.App.Views;

/// <summary>AI agents working in the open project.</summary>
public sealed partial class MainWindow
{
    /// <summary>Whether and how agents connect; null until <see cref="UseAgents"/>.</summary>
    public AgentsViewModel? Agents { get; private set; }

    /// <summary>Lets the user switch on the server for agents, which starts now when it was left on.</summary>
    /// <param name="simulators">The simulators an agent can ask about.</param>
    /// <param name="settings">Where the choice is kept; none in tests that do not need it.</param>
    /// <param name="port">The port to listen on when it is free.</param>
    public AgentsViewModel UseAgents(SimulatorRegistry simulators, SettingsService? settings = null, int port = HttpAgentServer.DefaultPort)
    {
        var host = new WindowAgentHost(this, simulators);
        Agents = new AgentsViewModel(key => HttpAgentServer.Start(host, port, key), settings)
        {
            Copy = text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask,
        };
        SettingsPage.Agents = Agents;
        StatusAgents.DataContext = Agents;
        Closed += (_, _) => _ = Agents.DisposeAsync().AsTask();
        return Agents;
    }
}
