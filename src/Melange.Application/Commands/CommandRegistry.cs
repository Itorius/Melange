namespace Melange.Application.Commands;

/// <summary>Two or more commands bound to one shortcut.</summary>
public sealed record ShortcutConflict(string Shortcut, IReadOnlyList<string> CommandIds);

/// <summary>
/// Every command the front end offers, and which shortcuts reach them: the defaults, replaced
/// per command by the user's overrides (stored in the settings by command id). Menus, toolbars,
/// the command palette and the keyboard handler all read from here, so an action cannot be
/// reachable in one place and missing in another.
/// </summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, CommandInfo> _commands = new(StringComparer.Ordinal);
    private readonly List<CommandInfo> _ordered = [];
    private readonly Dictionary<string, string> _overrides = new(StringComparer.Ordinal);

    /// <summary>Raised when the shortcuts change.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<CommandInfo> All => _ordered;

    /// <summary>The user's overrides: command id to shortcut, "" for unbound.</summary>
    public IReadOnlyDictionary<string, string> Overrides => _overrides;

    public void Register(CommandInfo command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Id))
        {
            throw new ArgumentException("A command needs an id.", nameof(command));
        }

        if (command.DefaultShortcuts.FirstOrDefault(s => Shortcut.Normalize(s) != s) is { } bad)
        {
            throw new ArgumentException($"{command.Id}: \"{bad}\" is not a shortcut in canonical form ({Shortcut.Normalize(bad) ?? "invalid"}).", nameof(command));
        }

        if (command.ViewKey is { } key && Shortcut.Normalize(key) != key)
        {
            throw new ArgumentException($"{command.Id}: \"{key}\" is not a shortcut in canonical form.", nameof(command));
        }

        if (!_commands.TryAdd(command.Id, command))
        {
            throw new InvalidOperationException($"The command {command.Id} is already registered.");
        }

        _ordered.Add(command);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public CommandInfo? Find(string id) => _commands.GetValueOrDefault(id);

    /// <summary>The shortcuts that reach <paramref name="id"/> now.</summary>
    public IReadOnlyList<string> ShortcutsFor(string id)
    {
        if (_overrides.TryGetValue(id, out var shortcut))
        {
            return shortcut.Length == 0 ? [] : [shortcut];
        }

        return _commands.TryGetValue(id, out var command) ? command.DefaultShortcuts : [];
    }

    /// <summary>The first shortcut of <paramref name="id"/>, for menus and tooltips; null for none.</summary>
    public string? PrimaryShortcut(string id) => ShortcutsFor(id).FirstOrDefault();

    /// <summary>What menus and tooltips show for <paramref name="id"/>: its first shortcut, else the key of its view; null for none.</summary>
    public string? ShownShortcut(string id) => PrimaryShortcut(id) ?? Find(id)?.ViewKey;

    /// <summary>The command <paramref name="shortcut"/> runs, or null. With a conflict, the first registered wins.</summary>
    public string? CommandFor(string shortcut)
    {
        var normalized = Shortcut.Normalize(shortcut);
        return normalized is null ? null : _ordered.FirstOrDefault(c => ShortcutsFor(c.Id).Contains(normalized))?.Id;
    }

    /// <summary>
    /// Binds <paramref name="id"/> to <paramref name="shortcut"/> alone (null or "" unbinds it;
    /// the default shortcut resets the override). Returns the other commands that also use it,
    /// for the user to resolve.
    /// </summary>
    public IReadOnlyList<string> SetShortcut(string id, string? shortcut)
    {
        var command = Find(id) ?? throw new ArgumentException($"Unknown command {id}.", nameof(id));
        var normalized = string.IsNullOrWhiteSpace(shortcut) ? "" : Shortcut.Normalize(shortcut)
            ?? throw new ArgumentException($"\"{shortcut}\" is not a shortcut.", nameof(shortcut));

        var isDefault = normalized.Length == 0
            ? command.DefaultShortcuts.Count == 0
            : command.DefaultShortcuts is [var only] && only == normalized;
        if (isDefault)
        {
            _overrides.Remove(id);
        }
        else
        {
            _overrides[id] = normalized;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return normalized.Length == 0 ? [] : [.. _ordered.Where(c => c.Id != id && ShortcutsFor(c.Id).Contains(normalized)).Select(c => c.Id)];
    }

    /// <summary>Back to the default shortcuts for <paramref name="id"/>.</summary>
    public void ResetShortcut(string id)
    {
        if (_overrides.Remove(id))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Replaces the overrides with saved ones; unknown commands and invalid shortcuts are kept
    /// (a later version may know them) but have no effect.
    /// </summary>
    public void LoadOverrides(IReadOnlyDictionary<string, string> overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        _overrides.Clear();
        foreach (var (id, shortcut) in overrides)
        {
            var normalized = shortcut.Length == 0 ? "" : Shortcut.Normalize(shortcut);
            if (normalized is not null)
            {
                _overrides[id] = normalized;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Every shortcut bound to more than one command.</summary>
    public IReadOnlyList<ShortcutConflict> Conflicts() =>
        [.. _ordered
            .SelectMany(c => ShortcutsFor(c.Id).Select(s => (Shortcut: s, c.Id)))
            .GroupBy(p => p.Shortcut, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => new ShortcutConflict(g.Key, [.. g.Select(p => p.Id)]))];
}
