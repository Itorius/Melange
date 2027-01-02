using System.Buffers;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Melange.Simulation.Provisioning;

public enum InstallStage
{
    Downloading,
    Checking,

    /// <summary>The archive is being unpacked.</summary>
    Unpacking,

    /// <summary>The vendor's installer is open and the user works in it. It can no longer be cancelled from Melange.</summary>
    Installing,
}

/// <summary>How far an installation is.</summary>
/// <param name="Stage">What is going on.</param>
/// <param name="Received">Bytes downloaded so far.</param>
/// <param name="Total">Bytes to download.</param>
public sealed record InstallProgress(InstallStage Stage, long Received = 0, long Total = 0);

public enum InstallStatus
{
    /// <summary>The vendor's installer closed without reporting a problem. Detection says whether the simulator is there.</summary>
    Finished,

    /// <summary>Installed, and Windows has to restart to complete it.</summary>
    RestartNeeded,

    /// <summary>The user cancelled the download or the vendor's installer.</summary>
    Cancelled,

    Failed,
}

/// <summary>How an installation ended.</summary>
/// <param name="Status">Whether it worked.</param>
/// <param name="Message">What went wrong, for the user; null when nothing did.</param>
public sealed record InstallResult(InstallStatus Status, string? Message = null);

/// <summary>Runs a program, waits for it, and returns its exit code.</summary>
public delegate Task<int> ProgramRunner(string program, IReadOnlyList<string> arguments);

/// <summary>
/// Downloads a simulator's installer from its vendor, checks it, and opens it, or unpacks it when it is an archive. The vendor's installer runs with its own
/// windows, so the user accepts the vendor's licence there; Melange never does that for them. A file that fails its check
/// is deleted and never opened.
/// </summary>
/// <param name="http">Must not follow redirects by itself (<see cref="CreateClient"/>), so each address can be checked.</param>
/// <param name="folder">Where the installer is kept while it is needed.</param>
/// <param name="run">Runs programs; tests pass their own.</param>
/// <param name="programs">Where archives are unpacked: the folder of the programs only this user has.</param>
public sealed class SimulatorInstaller(HttpClient http, string folder, ProgramRunner? run = null, string? programs = null)
{
    private const int MaxRedirects = 5;
    private const int BufferSize = 128 * 1024;
    private const int MaxDictionary = 256 * 1024 * 1024;

    // Windows Installer's exit codes.
    private const int MsiCancelled = 1602;
    private const int MsiBusy = 1618;
    private const int MsiBlockedByPolicy = 1625;
    private const int MsiRestartStarted = 1641;
    private const int MsiRestartNeeded = 3010;

    private readonly string _programs = programs ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
    private readonly ProgramRunner _run = run ?? RunProgramAsync;

    /// <summary>Give up on a server that sends nothing for this long.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A client for <see cref="SimulatorInstaller"/>.</summary>
    public static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Melange");
        return client;
    }

    /// <summary>Downloads, checks and opens the installer, and waits until the user is done with it.</summary>
    public async Task<InstallResult> InstallAsync(SimulatorDownload download, IProgress<InstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(download);
        // A name of its own, so nothing left from an earlier try is in the way.
        var file = Path.Combine(folder, $"{download.SimulatorId}-{Guid.NewGuid():N}{ExtensionFor(download)}");
        try
        {
            Directory.CreateDirectory(folder);
            var hash = await DownloadAsync(download, file, progress, cancellationToken).ConfigureAwait(false);
            progress?.Report(new InstallProgress(InstallStage.Checking));
            if (!string.Equals(download.Sha256, hash, StringComparison.OrdinalIgnoreCase))
            {
                return new InstallResult(InstallStatus.Failed, $"The downloaded file is not the one Melange expects from {download.Vendor}, so it was deleted without opening it.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (download.ArchiveFolder is { } archiveFolder)
            {
                progress?.Report(new InstallProgress(InstallStage.Unpacking));
                return await Task.Run(() => Unpack(download, file, archiveFolder, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(new InstallProgress(InstallStage.Installing));
            return await OpenAsync(download, file).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new InstallResult(InstallStatus.Cancelled);
        }
        catch (OperationCanceledException)
        {
            return new InstallResult(InstallStatus.Failed, "The download stopped: the server sent nothing for too long.");
        }
        catch (HttpRequestException e)
        {
            return new InstallResult(InstallStatus.Failed, e.StatusCode is { } status
                ? $"{download.Url.Host} did not give the installer (HTTP {(int)status})."
                : $"The installer could not be downloaded: {e.Message}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new InstallResult(InstallStatus.Failed, e.Message);
        }
        finally
        {
            Delete(file);
        }
    }

    // An archive that could be run to unpack itself is kept as what it is used as.
    private static string ExtensionFor(SimulatorDownload download) =>
        download.ArchiveFolder is null ? ".msi" : Path.GetExtension(download.Url.AbsolutePath) is var extension && extension == ".exe" ? ".7z" : extension;

    /// <summary>Saves the installer to <paramref name="file"/> and returns its SHA-256 in hex.</summary>
    private async Task<string> DownloadAsync(SimulatorDownload download, string file, IProgress<InstallProgress>? progress, CancellationToken cancellationToken)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(StallTimeout);
        progress?.Report(new InstallProgress(InstallStage.Downloading, 0, download.SizeInBytes));
        using var response = await GetAsync(download, stall.Token).ConfigureAwait(false);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            await using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long received = 0;
            while (true)
            {
                stall.CancelAfter(StallTimeout);
                var read = await source.ReadAsync(buffer.AsMemory(0, BufferSize), stall.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                if (received > download.SizeInBytes)
                {
                    // Not the file it should be; the check tells that without filling the disk first.
                    break;
                }

                progress?.Report(new InstallProgress(InstallStage.Downloading, received, download.SizeInBytes));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Asks for the file, following redirects only within the vendor's domain.</summary>
    private async Task<HttpResponseMessage> GetAsync(SimulatorDownload download, CancellationToken cancellationToken)
    {
        var address = download.Url;
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            if (!download.Allows(address))
            {
                throw new HttpRequestException($"{address.Host} is not a site of {download.Vendor}.");
            }

            var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
                && response.Headers.Location is { } location)
            {
                address = new Uri(address, location);
                response.Dispose();
                continue;
            }

            try
            {
                return response.EnsureSuccessStatusCode();
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        throw new HttpRequestException("The server redirected too many times.");
    }

    /// <summary>Opens the installer and waits. Not cancellable: stopping an installer half way could leave a broken install.</summary>
    private async Task<InstallResult> OpenAsync(SimulatorDownload download, string file)
    {
        var msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        var exitCode = await _run(msiexec, ["/i", file]).ConfigureAwait(false);
        return exitCode switch
        {
            0 => new InstallResult(InstallStatus.Finished),
            MsiRestartNeeded or MsiRestartStarted => new InstallResult(InstallStatus.RestartNeeded),
            MsiCancelled => new InstallResult(InstallStatus.Cancelled),
            MsiBusy => new InstallResult(InstallStatus.Failed, "Windows is installing something else. Try again when that is done."),
            MsiBlockedByPolicy => new InstallResult(InstallStatus.Failed, "This computer's policy does not allow the installation."),
            _ => new InstallResult(InstallStatus.Failed, $"{download.DisplayName}'s installer stopped with error {exitCode}."),
        };
    }

    /// <summary>
    /// Unpacks the archive beside where it goes and moves it there at the end, so that half of it is never found. Does not touch a
    /// folder that is there already.
    /// </summary>
    private InstallResult Unpack(SimulatorDownload download, string file, string archiveFolder, CancellationToken cancellationToken)
    {
        var target = Path.Combine(_programs, archiveFolder);
        if (Path.Exists(target))
        {
            return new InstallResult(InstallStatus.Failed, $"There is a folder {target} already. Rename or delete it, and try again.");
        }

        var unpacked = Path.Combine(_programs, $".melange-{Guid.NewGuid():N}");
        try
        {
            var root = Path.GetFullPath(Directory.CreateDirectory(unpacked).FullName + Path.DirectorySeparatorChar);
            if (Path.GetExtension(file).ToUpperInvariant() is ".ZIP" or ".WHL") // A Python package is a zip archive.
            {
                // It refuses names that lead out of the folder.
                ZipFile.ExtractToDirectory(file, root);
            }
            else
            {
                UnpackSevenZip(file, root, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(download.IsArchiveWithoutFolder ? unpacked : Path.Combine(root, archiveFolder), target);
            return new InstallResult(InstallStatus.Finished);
        }
        catch (Exception e) when (e is SharpCompressException or InvalidDataException or InvalidOperationException)
        {
            return new InstallResult(InstallStatus.Failed, $"{download.DisplayName} could not be unpacked: {e.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(unpacked))
                {
                    Directory.Delete(unpacked, recursive: true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left behind; it has a name nothing looks for.
            }
        }
    }

    private static void UnpackSevenZip(string file, string root, CancellationToken cancellationToken)
    {
        // w64devkit needs more memory than SharpCompress allows for files one cannot trust. This one has passed its check.
        DictionarySizeLimits.Lzma2 = Math.Max(DictionarySizeLimits.Lzma2, MaxDictionary);
        using var archive = SevenZipArchive.OpenArchive(file, new ReaderOptions { LookForHeader = true });
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(Path.Combine(root, reader.Entry.Key ?? ""));
            if (!path.StartsWith(root, StringComparison.Ordinal))
            {
                throw new InvalidDataException("it has a file that belongs outside of it");
            }

            if (reader.Entry.IsDirectory)
            {
                Directory.CreateDirectory(path);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            reader.WriteEntryTo(output);
        }
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left behind; the next try uses another name.
        }
    }

    // Not ProcessRunner: it ties a process to Melange's lifetime, and an installer must not die with Melange.
    private static async Task<int> RunProgramAsync(string program, IReadOnlyList<string> arguments)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, arguments) { UseShellExecute = false })
            ?? throw new IOException($"{program} did not start.");
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    }
}
