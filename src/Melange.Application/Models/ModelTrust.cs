namespace Melange.Application.Models;

/// <summary>
/// The models that the user has agreed to run as native code, by the SHA-256 of their content: a model that changes is another one. They are in a file
/// of this user and never in a project, which could bring its own permission along otherwise. Thread-safe.
/// </summary>
/// <param name="path">The file, with a hash on each line.</param>
public sealed class ModelTrust(string path)
{
    private readonly Lock _lock = new();
    private HashSet<string>? _hashes;

    /// <summary>Where it is kept for this user.</summary>
    public static string DefaultPath() => Path.Combine(Settings.AppFolders.State(), "trusted-models.txt");

    public bool Contains(string hash)
    {
        lock (_lock)
        {
            return Hashes().Contains(hash);
        }
    }

    /// <summary>Keeps the user's yes. When it can't be written it counts until Melange closes.</summary>
    public void Add(IEnumerable<string> hashes)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        lock (_lock)
        {
            var added = hashes.Where(Hashes().Add).ToList();
            if (added.Count == 0)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllLines(path, added);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Asked again the next time.
            }
        }
    }

    private HashSet<string> Hashes()
    {
        if (_hashes is null)
        {
            try
            {
                _hashes = File.Exists(path) ? File.ReadLines(path).Select(l => l.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Asking again does no harm.
            }

            _hashes ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        return _hashes;
    }
}
