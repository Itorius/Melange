using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.IO;
using Melange.Schematic;
using Melange.Schematic.Editing;

namespace Melange.Application;

/// <summary>
/// An open project (docs/architecture/10-automation-mcp.md): it owns the current snapshot and
/// applies changes one at a time, whoever sends them (CLI, UI, MCP). Schematic edits go through
/// an undo history; readers always see a consistent snapshot. Thread-safe.
/// </summary>
public sealed class DocumentSession
{
    private readonly Lock _lock = new();

    // Taken before _lock is released and held while Changed is raised, so listeners see changes
    // in the order they were made, one at a time.
    private readonly Lock _notify = new();
    private readonly EditHistory<SchematicDocument> _history;
    private Project _project;

    private DocumentSession(Project project, string? path)
    {
        _project = project;
        Path = path;
        _history = new EditHistory<SchematicDocument>(project.Schematic);
    }

    /// <summary>Raised after every change, with the project before and after.</summary>
    public event EventHandler<ProjectChangedEventArgs>? Changed;

    /// <summary>The project file, or null for a project that was never saved.</summary>
    public string? Path { get; private set; }

    /// <summary>The project folder, or null for a project that was never saved.</summary>
    public string? Folder => Path is null ? null : System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path));

    public bool IsDirty { get; private set; }

    /// <summary>The current snapshot of the whole project.</summary>
    public Project Project
    {
        get
        {
            lock (_lock)
            {
                return _project;
            }
        }
    }

    public SchematicDocument Schematic => Project.Schematic;

    public string? UndoLabel
    {
        get
        {
            lock (_lock)
            {
                return _history.UndoLabel;
            }
        }
    }

    public string? RedoLabel
    {
        get
        {
            lock (_lock)
            {
                return _history.RedoLabel;
            }
        }
    }

    public static DocumentSession New(Project project) => new(project ?? throw new ArgumentNullException(nameof(project)), null);

    /// <summary>Opens a project; the session is null when it could not be read (see the diagnostics).</summary>
    public static (DocumentSession? Session, IReadOnlyList<Diagnostic> Diagnostics) Open(string projectFile)
    {
        var result = ProjectStore.Load(projectFile);
        return (result.Project is null ? null : new DocumentSession(result.Project, System.IO.Path.GetFullPath(projectFile)), result.Diagnostics);
    }

    /// <summary>
    /// Opens an autosaved copy as the project it was saved from: <see cref="Path"/> is <paramref name="originalPath"/>
    /// (null for a project never saved) and the session is dirty, so the next save writes the original file.
    /// </summary>
    public static (DocumentSession? Session, IReadOnlyList<Diagnostic> Diagnostics) Recover(string autosaveFile, string? originalPath)
    {
        var result = ProjectStore.Load(autosaveFile);
        if (result.Project is null)
        {
            return (null, result.Diagnostics);
        }

        var session = new DocumentSession(result.Project, originalPath is null ? null : System.IO.Path.GetFullPath(originalPath)) { IsDirty = true };
        return (session, result.Diagnostics);
    }

    /// <summary>The project and its folder, read together.</summary>
    public (Project Project, string? Folder) Snapshot()
    {
        lock (_lock)
        {
            return (_project, Folder);
        }
    }

    /// <summary>Saves to <paramref name="projectFile"/>, or to <see cref="Path"/>; raises <see cref="Changed"/> (sheet paths and dirty state change).</summary>
    public void Save(string? projectFile = null) => ChangeProject(project =>
    {
        var target = projectFile ?? Path ?? throw new InvalidOperationException("The project has never been saved; give a file name.");
        var saved = ProjectStore.Save(project, target);
        Path = System.IO.Path.GetFullPath(target);
        return saved;
    }, clean: true);

    /// <summary>Applies a schematic edit; throws <see cref="EditException"/> and changes nothing when it does not apply.</summary>
    public void Execute(SchematicEdit edit, bool mergeWithPrevious = false)
    {
        ArgumentNullException.ThrowIfNull(edit);
        Change(() => _history.Execute(edit, mergeWithPrevious));
    }

    public bool Undo() => Change(() => _history.Undo());

    public bool Redo() => Change(() => _history.Redo());

    public IReadOnlyList<SimulationProfile> Profiles => Project.Profiles;

    public SimulationProfile? FindProfile(string name) => Project.FindProfile(name);

    /// <summary>Adds a profile, or replaces the one with the same name (ignoring case).</summary>
    public void UpsertProfile(SimulationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ChangeProject(p =>
        {
            var index = p.Profiles.FindIndex(x => string.Equals(x.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
            return p with { Profiles = index < 0 ? p.Profiles.Add(profile) : p.Profiles.SetItem(index, profile) };
        });
    }

    private T Change<T>(Func<T> action)
    {
        Project before, after;
        T result;
        _lock.Enter();
        try
        {
            before = _project;
            result = action();
            if (!ReferenceEquals(_history.Current, _project.Schematic))
            {
                _project = _project with { Schematic = _history.Current };
                IsDirty = true;
            }

            after = _project;
            _notify.Enter();
        }
        finally
        {
            _lock.Exit();
        }

        Notify(before, after, wasClean: false);
        return result;
    }

    private void Notify(Project before, Project after, bool wasClean)
    {
        try
        {
            if (!ReferenceEquals(before, after) || wasClean)
            {
                Changed?.Invoke(this, new ProjectChangedEventArgs(before, after));
            }
        }
        finally
        {
            _notify.Exit();
        }
    }

    private void Change(Action action) => Change(() =>
    {
        action();
        return true;
    });

    private void ChangeProject(Func<Project, Project> update, bool clean = false)
    {
        Project before, after;
        bool cleaned;
        _lock.Enter();
        try
        {
            before = _project;
            _project = update(_project);
            cleaned = clean && IsDirty;
            IsDirty = !clean && (IsDirty || !ReferenceEquals(before, _project));
            after = _project;
            _notify.Enter();
        }
        finally
        {
            _lock.Exit();
        }

        Notify(before, after, cleaned);
    }
}

public sealed class ProjectChangedEventArgs(Project before, Project after) : EventArgs
{
    public Project Before { get; } = before;

    public Project After { get; } = after;
}
