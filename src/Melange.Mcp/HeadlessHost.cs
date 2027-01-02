using System.Collections.Concurrent;
using Melange.Application;
using Melange.Application.Models;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Simulation;

namespace Melange.Mcp;

/// <summary>
/// The project of a server without a window (<c>melange mcp --project</c>). It works in one folder: only projects in it can
/// be opened or made, and nothing outside it is read or written.
/// </summary>
public sealed class HeadlessHost : IAgentHost, IDisposable
{
    public const string ProjectExtension = ".mproj";

    private readonly BlockingCollection<Action> _work = [];
    private readonly Thread _thread;

    /// <param name="folder">The folder the agent may work in; made when a project is made in it.</param>
    /// <param name="library">The parts.</param>
    /// <param name="simulators">The simulators.</param>
    /// <param name="models">Compiles Verilog-A models, those that the user has agreed to; null where circuits with them cannot run.</param>
    /// <param name="code">Compiles the code blocks of projects that the user has agreed to; null where circuits with them cannot run.</param>
    public HeadlessHost(string folder, LibraryCatalog library, SimulatorRegistry simulators, VerilogAModels? models = null, CodeBlocks? code = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        Library = library;
        Simulators = simulators;
        Runs = new RunController(new SimulationService(new NetlistService(library), null, models, code));

        // Avalonia's controls belong to the thread that first uses them, so one thread makes every picture.
        _thread = new Thread(Work) { IsBackground = true, Name = "Melange agent" };
        _thread.Start();
    }

    /// <summary>The folder the agent may work in.</summary>
    public string Folder { get; }

    public DocumentSession? Session { get; private set; }

    public LibraryCatalog Library { get; }

    public SimulatorRegistry Simulators { get; }

    public RunController Runs { get; }

    public Task<DocumentSession> OpenAsync(string path, bool create, CancellationToken cancellationToken) => InvokeAsync(() => Open(path, create));

    public async Task<SimulatorInstallation?> LocateAsync(ISimulatorBackend backend, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(backend);
        return (await backend.DetectAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    public async Task<RunResult> RunAsync(string profile, ISimulatorBackend backend, SimulatorInstallation installation, SimulationRunOptions options)
    {
        var result = await Runs.RunAsync(Session!, profile, backend, installation, options).ConfigureAwait(false);

        // The result tools open the files when they need them; kept open, they could not be deleted.
        result.Dataset?.Dispose();
        return result;
    }

    public Task SaveAsync() => InvokeAsync(() =>
    {
        Session!.Save();
        return true;
    });

    public Task<T> InvokeAsync<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() =>
        {
            try
            {
                done.SetResult(action());
            }
#pragma warning disable CA1031 // Goes to the caller.
            catch (Exception e)
#pragma warning restore CA1031
            {
                done.SetException(e);
            }
        });
        return done.Task;
    }

    /// <summary>The project files in the folder and the folders directly below it, relative to it.</summary>
    public IReadOnlyList<string> Projects()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        return [.. Directory.EnumerateFiles(Folder, "*" + ProjectExtension, options).Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase)];
    }

    public void Dispose()
    {
        _work.CompleteAdding();
        _thread.Join();
        _work.Dispose();
    }

    private void Work()
    {
        foreach (var action in _work.GetConsumingEnumerable())
        {
            action();
        }
    }

    private DocumentSession Open(string path, bool create)
    {
        var file = Resolve(path);
        if (create)
        {
            if (File.Exists(file))
            {
                throw new ToolException($"{path} exists already. Open it without create, or choose another name.");
            }

            // Sheets and runs are in folders next to the project file, so two projects in one folder would overwrite each other.
            var home = Path.GetDirectoryName(file)!;
            if (Directory.Exists(home) && (Directory.EnumerateFiles(home, "*" + ProjectExtension).Any() || Directory.Exists(Path.Combine(home, "sheets"))))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                throw new ToolException($"That folder has a project already, and each needs its own. Use {name}/{name}{ProjectExtension}, for example.");
            }

            RequireSaved();
            Directory.CreateDirectory(home);
            var project = new Project(Path.GetFileNameWithoutExtension(file)) { Schematic = SchematicDocument.Empty.AddSheet(new Sheet(Core.ObjectId.NewId(), "Main")) };
            var made = DocumentSession.New(project);
            made.Save(file);
            return Session = made;
        }

        if (!File.Exists(file))
        {
            var there = Projects();
            throw new ToolException($"There is no project {path}. {(there.Count == 0 ? "The folder has no projects yet; make one with create." : $"The folder has: {string.Join(", ", there)}.")}");
        }

        if (Session?.Path is { } current && string.Equals(current, file, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return Session;
        }

        RequireSaved();
        var (session, diagnostics) = DocumentSession.Open(file);
        return Session = session ?? throw new ToolException($"{path} could not be opened: {string.Join(" ", diagnostics.Select(d => d.Message))}");
    }

    private void RequireSaved()
    {
        if (Session is { IsDirty: true })
        {
            throw new ToolException($"{Session.Project.Name} has changes that are not saved. Call save_project first.");
        }
    }

    /// <summary>The full path of a project in the folder; anything that leads out of it, also by a link, is refused.</summary>
    private string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
        {
            throw new ToolException($"Give a project file ({ProjectExtension}) in the project folder.");
        }

        var file = Path.GetFullPath(Path.HasExtension(path) ? path : path + ProjectExtension, Folder);
        var relative = Path.GetRelativePath(Folder, file);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ToolException($"{path} is outside the project folder. Only projects in that folder can be opened.");
        }

        if (!Path.GetExtension(file).Equals(ProjectExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolException($"{path} is not a project file ({ProjectExtension}).");
        }

        for (var at = file; at is not null && at.Length > Folder.Length; at = Path.GetDirectoryName(at))
        {
            if (new FileInfo(at).LinkTarget is not null)
            {
                throw new ToolException($"{path} goes through a link. Only projects that are in the project folder themselves can be opened.");
            }
        }

        return file;
    }
}
