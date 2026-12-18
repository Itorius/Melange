using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Melange.Core.Diagnostics;
using Melange.IO;

namespace Melange.Application.Autosave;

/// <summary>An autosaved copy left by a Melange that did not close normally.</summary>
/// <param name="Folder">The copy's folder in the state folder.</param>
/// <param name="ProjectFile">The copy's project file.</param>
/// <param name="OriginalPath">The project file it is a copy of; null for a project never saved.</param>
/// <param name="Name">The project's name.</param>
/// <param name="SavedAt">When the copy was made.</param>
public sealed record RecoveryEntry(string Folder, string ProjectFile, string? OriginalPath, string Name, DateTimeOffset SavedAt)
{
    /// <summary>The project's file name, or its name when it was never saved.</summary>
    public string DisplayName => OriginalPath is null ? Name : System.IO.Path.GetFileName(OriginalPath);
}

/// <summary>
/// Keeps copies of open projects with unsaved changes in the per-user state folder
/// (<c>autosave/&lt;slot&gt;/</c>), so they can be offered back after a crash. It never writes the project
/// file itself. A copy is removed when its project is saved, closed or discarded; one left behind by a
/// process that is no longer running is <see cref="Pending"/>.
/// </summary>
public sealed class AutosaveStore
{
    public const string FolderName = "autosave";
    public const string InfoFileName = "recovery.json";
    public const string ProjectFileName = "project" + ProjectStore.ProjectExtension;

    /// <summary>How often the app saves a copy of a changed project.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly ConditionalWeakTable<DocumentSession, Slot> _slots = new();
    private readonly int _processId;
    private readonly long _processStarted;

    /// <param name="stateFolder">The per-user state folder (<see cref="Settings.AppFolders.State"/>).</param>
    public AutosaveStore(string stateFolder)
        : this(stateFolder, Environment.ProcessId, ProcessStart(Environment.ProcessId))
    {
    }

    /// <summary>For tests: copies made as if by another process.</summary>
    internal AutosaveStore(string stateFolder, int processId, long processStarted)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateFolder);
        Root = System.IO.Path.Combine(stateFolder, FolderName);
        _processId = processId;
        _processStarted = processStarted;
    }

    /// <summary>The folder that holds one subfolder per copy.</summary>
    public string Root { get; }

    /// <summary>
    /// Saves a copy of <paramref name="session"/> when it has changes not in its file and not already in the
    /// copy; removes the copy when it has none. Returns whether a copy was written. Safe to call off the UI thread.
    /// </summary>
    public bool Save(DocumentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var slot = _slots.GetValue(session, _ => new Slot(System.IO.Path.Combine(Root, Guid.NewGuid().ToString("N"))));
        var (project, _) = session.Snapshot();
        if (!session.IsDirty)
        {
            Clear(session);
            return false;
        }

        lock (slot)
        {
            if (ReferenceEquals(slot.Saved, project) || project.IsReadOnly)
            {
                return false;
            }

            Directory.CreateDirectory(slot.Folder);
            ProjectStore.Save(project, System.IO.Path.Combine(slot.Folder, ProjectFileName));
            var info = new RecoveryInfo(session.Path, project.Name, DateTimeOffset.Now, _processId, _processStarted);
            var infoFile = System.IO.Path.Combine(slot.Folder, InfoFileName);
            File.WriteAllText(infoFile + ".tmp", JsonSerializer.Serialize(info, Options));
            File.Move(infoFile + ".tmp", infoFile, overwrite: true);
            slot.Saved = project;
            return true;
        }
    }

    /// <summary>Removes the copy of <paramref name="session"/>: it was saved, closed or discarded.</summary>
    public void Clear(DocumentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (_slots.TryGetValue(session, out var slot))
        {
            lock (slot)
            {
                Delete(slot.Folder);
                slot.Saved = null;
            }
        }
    }

    /// <summary>Copies left by Melange processes that are no longer running, newest first.</summary>
    public IReadOnlyList<RecoveryEntry> Pending()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }

        var entries = new List<RecoveryEntry>();
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            var projectFile = System.IO.Path.Combine(folder, ProjectFileName);
            if (ReadInfo(System.IO.Path.Combine(folder, InfoFileName)) is not { } info || !File.Exists(projectFile))
            {
                continue;
            }

            if ((info.ProcessId == _processId && info.ProcessStarted == _processStarted) || IsRunning(info.ProcessId, info.ProcessStarted))
            {
                continue;
            }

            entries.Add(new RecoveryEntry(folder, projectFile, info.OriginalPath, info.Name, info.SavedAt));
        }

        return [.. entries.OrderByDescending(e => e.SavedAt)];
    }

    /// <summary>
    /// Opens a copy as the project it was saved from, dirty, and removes the copy; the session's next autosave
    /// makes a new one. The session is null when the copy could not be read; the copy is kept then.
    /// </summary>
    public (DocumentSession? Session, IReadOnlyList<Diagnostic> Diagnostics) Recover(RecoveryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var result = DocumentSession.Recover(entry.ProjectFile, entry.OriginalPath);
        if (result.Session is not null)
        {
            Discard(entry);
        }

        return result;
    }

    /// <summary>Deletes a copy the user does not want back.</summary>
    public void Discard(RecoveryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(entry.Folder)) == System.IO.Path.GetFullPath(Root))
        {
            Delete(entry.Folder);
        }
    }

    private static RecoveryInfo? ReadInfo(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<RecoveryInfo>(File.ReadAllText(file), Options) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the next start to offer or clean up.
        }
    }

    private static bool IsRunning(int processId, long started)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && ProcessStart(process) == started;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    private static long ProcessStart(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return ProcessStart(process);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return 0;
        }
    }

    // Process ids are reused; the start time tells a new process with an old id apart.
    private static long ProcessStart(Process process)
    {
        try
        {
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return 0;
        }
    }

    private sealed class Slot(string folder)
    {
        public string Folder { get; } = folder;

        public Melange.IO.Project? Saved { get; set; }
    }

    private sealed record RecoveryInfo(string? OriginalPath, string Name, DateTimeOffset SavedAt, int ProcessId, long ProcessStarted);
}
