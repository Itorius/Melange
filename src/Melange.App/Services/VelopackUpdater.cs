using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace Melange.App.Services;

/// <summary>Updates from the releases that <c>build/pack.ps1</c> makes (docs/architecture/12-releases.md).</summary>
public sealed class VelopackUpdater : IAppUpdater
{
    private readonly string _url;
    private UpdateManager _manager;
    private UpdateInfo? _found;

    /// <param name="url">A GitHub repository whose releases hold the versions, or any other folder or address with the packed files.</param>
    public VelopackUpdater(string url)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        _url = url;
        _manager = Manager(url, betas: false);
    }

    /// <summary>The address built into this copy (<c>UpdateUrl</c> in the project file).</summary>
    public static string DefaultUrl { get; } =
        typeof(VelopackUpdater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "UpdateUrl").Value!;

    public string CurrentVersion => _manager.CurrentVersion?.ToString() ?? BuildVersion;

    public bool CanUpdate => _manager.IsInstalled;

    public string? ReadyVersion => CanUpdate ? _manager.UpdatePendingRestart?.Version.ToString() : null;

    // Without the commit that follows a "+".
    private static string BuildVersion =>
        typeof(VelopackUpdater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public async Task<string?> CheckAsync(bool betas)
    {
        // A manager keeps the source it was made with.
        _manager = Manager(_url, betas);
        _found = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
        return _found?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken = default) =>
        _manager.DownloadUpdatesAsync(_found ?? throw new InvalidOperationException("No update was found."), progress, cancellationToken);

    public void InstallAfterExit(IReadOnlyList<string> arguments) =>
        _manager.WaitExitThenApplyUpdates(_manager.UpdatePendingRestart, silent: false, restart: true, [.. arguments]);

    // Only GitHub marks pre-releases; any other address gives all it has.
    private static UpdateManager Manager(string url, bool betas) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host == "github.com"
            ? new UpdateManager(new GithubSource(url, accessToken: null, prerelease: betas))
            : new UpdateManager(url);
}
