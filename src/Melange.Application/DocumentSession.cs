using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.IO;
using Melange.Results.Expressions;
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
    private readonly EditHistory<ProjectState> _history;
    private Project _project;

    // The state that the project has now. Its schematic has the code it was made with, and the project has that of now.
    private ProjectState _state;

    // The renames that the project's expressions and layouts have followed, and the project before and after each.
    private ImmutableList<ChangedNames> _renames = [];
    private readonly Dictionary<ChangedNames, (Project Before, Project After)> _renamed = [];

    private DocumentSession(Project project, string? path)
    {
        _project = project;
        Path = path;
        _state = new ProjectState(project.Schematic, project.Profiles);
        _history = new EditHistory<ProjectState>(_state);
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

    /// <summary>A new project whose content would be lost if it were closed without saving, such as an imported one.</summary>
    public static DocumentSession NewUnsaved(Project project) => new(project ?? throw new ArgumentNullException(nameof(project)), null) { IsDirty = true };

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
        session.RereadCode();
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
        var isMoved = !PathComparer.Equals(Folder, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(target)));
        var saved = ProjectStore.Save(isMoved ? WithCodeOfNow(project) : project, target, withCode: isMoved);
        Path = System.IO.Path.GetFullPath(target);
        return saved;
    }, clean: true);

    /// <summary>
    /// Reads the sources of the code blocks again, which the user edits with other programs: the files are what counts, so this is no undo step and no
    /// change to save.
    /// </summary>
    public void RereadCode() => ChangeProject(WithCodeOfNow, isContent: false);

    /// <summary>Writes sources of code blocks, at once as the files are what counts.</summary>
    /// <exception cref="InvalidOperationException">The project was never saved, so it has no folder.</exception>
    /// <exception cref="IOException">A file could not be written.</exception>
    public void WriteCode(params IReadOnlyCollection<CodeFile> files)
    {
        ProjectStore.WriteCode(Folder ?? throw new InvalidOperationException("The project has never been saved."), files);
        RereadCode();
    }

    private Project WithCodeOfNow(Project project) =>
        Folder is { } folder && ProjectStore.ReadCode(folder) is { } code && !code.SequenceEqual(project.Schematic.Code)
            ? project with { Schematic = project.Schematic with { Code = code } }
            : project;

    /// <summary>Applies a schematic edit; throws <see cref="EditException"/> and changes nothing when it does not apply.</summary>
    public void Execute(SchematicEdit edit, bool mergeWithPrevious = false)
    {
        ArgumentNullException.ThrowIfNull(edit);
        Execute(new SchematicChange(edit), mergeWithPrevious);
    }

    /// <summary>
    /// Applies a project edit (profiles, or schematic and profiles together) as one undo step; throws
    /// <see cref="EditException"/> and changes nothing when it does not apply.
    /// </summary>
    public void Execute(ProjectEdit edit, bool mergeWithPrevious = false)
    {
        ArgumentNullException.ThrowIfNull(edit);
        Change(() => _history.Execute(edit, mergeWithPrevious));
    }

    public bool Undo() => Change(() => _history.Undo());

    public bool Redo() => Change(() => _history.Redo());

    public IReadOnlyList<SimulationProfile> Profiles => Project.Profiles;

    public SimulationProfile? FindProfile(string name) => Project.FindProfile(name);

    /// <summary>Adds a profile, or replaces the one with the same name (ignoring case), as an undo step.</summary>
    public void UpsertProfile(SimulationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Execute(FindProfile(profile.Name) is { } existing ? new UpdateProfile(existing.Name, profile) : new AddProfile(profile));
    }

    /// <summary>
    /// The profile the user runs (the toolbar's pick): the one set with <see cref="SetActiveProfile"/>, or the first
    /// when that is gone or none was set; null when the project has no profiles.
    /// </summary>
    public SimulationProfile? ActiveProfile
    {
        get
        {
            var project = Project;
            return (project.ActiveProfile is { } name ? project.FindProfile(name) : null) ?? project.Profiles.FirstOrDefault();
        }
    }

    /// <summary>Picks the profile to run. Not an undo step; saved with the project.</summary>
    public void SetActiveProfile(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        ChangeProject(p => p.FindProfile(name) is { } profile
            ? string.Equals(p.ActiveProfile, profile.Name, StringComparison.Ordinal) ? p : p with { ActiveProfile = profile.Name }
            : throw new EditException($"There is no profile named '{name}'."));
    }

    /// <summary>Picks the simulator the project runs on, by its id. Not an undo step; saved with the project.</summary>
    public void SetSimulator(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ChangeProject(p => string.Equals(p.PreferredSimulator, id, StringComparison.OrdinalIgnoreCase) ? p : p with { PreferredSimulator = id });
    }

    /// <summary>How a profile's results were last plotted; null when they have not been.</summary>
    public PlotLayout? PlotLayoutOf(string profileName) =>
        Project.FindProfile(profileName) is { } profile ? Project.PlotLayouts.GetValueOrDefault(profile.Name) : null;

    /// <summary>Remembers how a profile's results are plotted. Not an undo step; saved with the project.</summary>
    public void SetPlotLayout(string profileName, PlotLayout layout)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        ArgumentNullException.ThrowIfNull(layout);
        ChangeProject(p => p.FindProfile(profileName) is not { } profile || Equals(p.PlotLayouts.GetValueOrDefault(profile.Name), layout)
            ? p
            : p with { PlotLayouts = p.PlotLayouts.Remove(profile.Name).Add(profile.Name, layout) });
    }

    /// <summary>Sets the expressions with a name, which every profile's plots can use. Not an undo step; saved with the project.</summary>
    public void SetExpressions(IReadOnlyList<NamedExpression> expressions)
    {
        ArgumentNullException.ThrowIfNull(expressions);
        ChangeProject(p => p.Expressions.SequenceEqual(expressions) ? p : p with { Expressions = [.. expressions] });
    }

    /// <summary>Gives a named expression another name, also where the other named ones and the plots use it.</summary>
    public void RenameExpression(string name, string newName)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(newName);
        ChangeProject(p => !p.Expressions.Exists(e => Is(e.Name)) ? p : p with
        {
            Expressions = [.. p.Expressions.Select(e => new NamedExpression(Is(e.Name) ? newName : e.Name, ExpressionNames.Rename(e.Formula, name, newName)))],
            PlotLayouts = p.PlotLayouts.SetItems(p.PlotLayouts.Select(l => KeyValuePair.Create(l.Key, l.Value with
            {
                Vectors = [.. l.Value.Vectors.Select(v => Is(v) ? newName : l.Value.Expressions.Contains(v) ? ExpressionNames.Rename(v, name, newName) : v)],
                Expressions = [.. l.Value.Expressions.Select(e => ExpressionNames.Rename(e, name, newName))],
            }))),
        });

        bool Is(string other) => string.Equals(other, name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keeps a result file with the project. Not an undo step; saved with the project.</summary>
    public void KeepResultFile(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var path = System.IO.Path.GetFullPath(file);
        ChangeProject(p => p.ResultFiles.Contains(path, PathComparer) ? p : p with { ResultFiles = p.ResultFiles.Add(path) });
    }

    /// <summary>Takes a result file out of the project; the file itself stays.</summary>
    public void ForgetResultFile(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var path = System.IO.Path.GetFullPath(file);
        ChangeProject(p => p.ResultFiles.Contains(path, PathComparer) ? p with { ResultFiles = p.ResultFiles.RemoveAll(f => PathComparer.Equals(f, path)) } : p);
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private T Change<T>(Func<T> action)
    {
        Project before, after;
        T result;
        var renamed = NamePairs.Empty;
        _lock.Enter();
        try
        {
            before = _project;
            result = action();
            var state = _history.Current;
            if (!ReferenceEquals(state.Schematic, _state.Schematic) || !ReferenceEquals(state.Profiles, _state.Profiles))
            {
                _state = state;
                (_project, renamed) = FollowRenames(_project, state.Renames);
                _project = _project with
                {
                    Schematic = ReferenceEquals(state.Schematic.Code, _project.Schematic.Code) ? state.Schematic : state.Schematic with { Code = _project.Schematic.Code },
                    Profiles = state.Profiles,
                    ActiveProfile = FollowActive(_project, state.Profiles),
                    PlotLayouts = FollowLayouts(_project, state.Profiles),
                };
                IsDirty = true;
            }

            after = _project;
            _notify.Enter();
        }
        finally
        {
            _lock.Exit();
        }

        Notify(before, after, wasClean: false, renamed);
        return result;
    }

    /// <summary>
    /// The project with the named expressions and plot layouts after renames that were made, or undone. Undone ones
    /// put back exactly what was there, unless it was changed meanwhile; then only the names go back.
    /// </summary>
    private (Project Project, NamePairs Names) FollowRenames(Project project, ImmutableList<ChangedNames> renames)
    {
        var common = _renames.Zip(renames).TakeWhile(r => ReferenceEquals(r.First, r.Second)).Count();
        var all = NamePairs.Empty;
        foreach (var undone in _renames.Skip(common).Reverse())
        {
            var (before, after) = _renamed.TryGetValue(undone, out var kept) ? kept : (project, project);
            project = project with
            {
                Expressions = project.Expressions.SequenceEqual(after.Expressions) ? before.Expressions : undone.Back(project.Expressions),
                PlotLayouts = project.PlotLayouts.ToImmutableDictionary(
                    l => l.Key,
                    l => Equals(after.PlotLayouts.GetValueOrDefault(l.Key), l.Value) && before.PlotLayouts.TryGetValue(l.Key, out var old) ? old : undone.Back(l.Value),
                    project.PlotLayouts.KeyComparer),
            };
            all = all.Then(undone.Old);
        }

        foreach (var made in renames.Skip(common))
        {
            var before = project;
            project = project with
            {
                Expressions = made.Forward(project.Expressions),
                PlotLayouts = project.PlotLayouts.ToImmutableDictionary(l => l.Key, l => made.Forward(l.Value), project.PlotLayouts.KeyComparer),
            };
            _renamed[made] = (before, project);
            all = all.Then(made.New);
        }

        _renames = renames;
        return (project, all);
    }

    /// <summary>
    /// The active profile's name after the profiles change: the same profile when it was renamed in place, and
    /// none (so the first is used) when it was removed.
    /// </summary>
    private static string? FollowActive(Project project, ImmutableList<SimulationProfile> profiles)
    {
        if (project.ActiveProfile is not { } active || profiles.Exists(p => string.Equals(p.Name, active, StringComparison.OrdinalIgnoreCase)))
        {
            return project.ActiveProfile;
        }

        var index = project.Profiles.FindIndex(p => string.Equals(p.Name, active, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && profiles.Count == project.Profiles.Count ? profiles[index].Name : null;
    }

    /// <summary>
    /// The plot layouts after the profiles change: a renamed profile keeps its layout. A removed profile's layout stays
    /// (an undo brings the profile back with it) but is not saved.
    /// </summary>
    private static ImmutableDictionary<string, PlotLayout> FollowLayouts(Project project, ImmutableList<SimulationProfile> profiles)
    {
        var layouts = project.PlotLayouts;
        if (layouts.IsEmpty)
        {
            return layouts;
        }

        if (profiles.Count != project.Profiles.Count)
        {
            return layouts;
        }

        var result = layouts;
        for (var i = 0; i < profiles.Count; i++)
        {
            var before = project.Profiles[i].Name;
            var after = profiles[i].Name;
            if (!string.Equals(before, after, StringComparison.OrdinalIgnoreCase) && layouts.TryGetValue(before, out var layout))
            {
                result = result.Remove(before).SetItem(after, layout);
            }
        }

        return result;
    }

    private void Notify(Project before, Project after, bool wasClean, NamePairs? renamed = null)
    {
        try
        {
            if (!ReferenceEquals(before, after) || wasClean)
            {
                Changed?.Invoke(this, new ProjectChangedEventArgs(before, after) { Renamed = renamed ?? NamePairs.Empty });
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

    private void ChangeProject(Func<Project, Project> update, bool clean = false, bool isContent = true)
    {
        Project before, after;
        bool cleaned;
        _lock.Enter();
        try
        {
            before = _project;
            _project = update(_project);
            cleaned = clean && IsDirty;
            IsDirty = !clean && (IsDirty || (isContent && !ReferenceEquals(before, _project)));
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

    /// <summary>The nets and parts that have another name now.</summary>
    public NamePairs Renamed { get; internal init; } = NamePairs.Empty;
}
