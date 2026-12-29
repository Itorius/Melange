namespace Melange.App.Services;

/// <summary>Finds, downloads and installs new versions of Melange.</summary>
public interface IAppUpdater
{
    /// <summary>The version that is running, such as <c>0.2.0</c>.</summary>
    string CurrentVersion { get; }

    /// <summary>Whether this copy can update itself: only one that the installer put there can.</summary>
    bool CanUpdate { get; }

    /// <summary>Whether updates cannot be read without a token, and none is set: Melange's repository is private.</summary>
    bool NeedsToken { get; }

    /// <summary>The GitHub token to read updates with; null for none.</summary>
    string? Token { get; set; }

    /// <summary>The version that is downloaded and waits for a restart; null for none.</summary>
    string? ReadyVersion { get; }

    /// <summary>Looks for a newer version; null when this is the newest. Throws when it cannot tell, as without a network.</summary>
    Task<string?> CheckAsync();

    /// <summary>Downloads the version <see cref="CheckAsync"/> found; reports percent from any thread.</summary>
    Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Installs the downloaded version once Melange has closed, then starts it with <paramref name="arguments"/>.
    /// The caller closes Melange right after.
    /// </summary>
    void InstallAfterExit(IReadOnlyList<string> arguments);
}
