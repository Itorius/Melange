using Melange.Application;
using Melange.Library.Sources;

namespace Melange.Mcp;

/// <summary>
/// What the tools work on: the open project and the services around it. The headless server has its own
/// (<see cref="HeadlessHost"/>).
/// </summary>
public interface IAgentHost
{
    /// <summary>The open project, or null when none is.</summary>
    DocumentSession? Session { get; }

    LibraryCatalog Library { get; }

    SimulatorRegistry Simulators { get; }

    /// <summary>Runs simulations, one at a time.</summary>
    RunController Runs { get; }

    /// <summary>
    /// Opens a project, or makes a new one, in the folder the agent may work in. Throws <see cref="ToolException"/> when
    /// that is not possible.
    /// </summary>
    Task<DocumentSession> OpenAsync(string path, bool create, CancellationToken cancellationToken);

    /// <summary>
    /// Runs something on the thread that edits the project and owns the drawing controls. Edits made there come one after
    /// another, so each one is planned on the schematic it changes.
    /// </summary>
    Task<T> InvokeAsync<T>(Func<T> action);
}

/// <summary>A tool could not do what was asked; the message tells the agent why and what to do instead.</summary>
public sealed class ToolException : Exception
{
    public ToolException()
    {
    }

    public ToolException(string message)
        : base(message)
    {
    }

    public ToolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
