using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Melange.Simulation.Provisioning;

namespace Melange.Simulation.Tests;

public sealed class SimulatorInstallerTests : IDisposable
{
    private static readonly byte[] Content = [.. Enumerable.Range(0, 300_000).Select(i => (byte)i)];

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("melange-install-");
    private readonly List<(string Program, IReadOnlyList<string> Arguments)> _runs = [];
    private readonly List<Uri> _asked = [];

    public void Dispose() => _folder.Delete(recursive: true);

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    private sealed class Reports : IProgress<InstallProgress>
    {
        public List<InstallProgress> All { get; } = [];

        public Action<InstallProgress>? Then { get; init; }

        public void Report(InstallProgress value)
        {
            All.Add(value);
            Then?.Invoke(value);
        }
    }

    private static SimulatorDownload Msi(string? sha256 = null) => new(
        "fake", "Fake", "Fake Inc.", "1.2", new Uri("https://files.example.com/fake.msi"), "example.com", Content.Length, sha256 ?? Convert.ToHexString(SHA256.HashData(Content)));

    private static HttpResponseMessage File() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Content) };

    private static HttpResponseMessage Redirect(string to) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(to, UriKind.RelativeOrAbsolute) } };

    private SimulatorInstaller Installer(Func<HttpRequestMessage, HttpResponseMessage>? answer = null, int exitCode = 0)
    {
        var http = new HttpClient(new Server(request =>
        {
            _asked.Add(request.RequestUri!);
            return (answer ?? (_ => File()))(request);
        }));
        return new SimulatorInstaller(http, _folder.FullName, (program, arguments) =>
        {
            Assert.Equal(Content, System.IO.File.ReadAllBytes(arguments[^1]));
            _runs.Add((program, arguments));
            return Task.FromResult(exitCode);
        });
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Downloads_checks_and_opens_the_installer_then_deletes_it()
    {
        var reports = new Reports();

        var result = await Installer().InstallAsync(Msi(), reports, Token);

        Assert.Equal(new InstallResult(InstallStatus.Finished), result);
        var (program, arguments) = Assert.Single(_runs);
        Assert.Equal("msiexec.exe", Path.GetFileName(program));
        // With its own windows: nothing here may accept the licence for the user.
        Assert.Equal("/i", arguments[0]);
        Assert.Equal(2, arguments.Count);
        Assert.EndsWith(".msi", arguments[1], StringComparison.Ordinal);
        Assert.Empty(_folder.GetFiles());
        Assert.Contains(new InstallProgress(InstallStage.Downloading, Content.Length, Content.Length), reports.All);
        Assert.Equal([InstallStage.Downloading, InstallStage.Checking, InstallStage.Installing], reports.All.Select(r => r.Stage).Distinct());
    }

    [Fact]
    public async Task A_file_with_another_hash_is_never_opened()
    {
        var result = await Installer().InstallAsync(Msi(new string('0', 64)), cancellationToken: Token);

        Assert.Equal(InstallStatus.Failed, result.Status);
        Assert.Contains("deleted without opening", result.Message, StringComparison.Ordinal);
        Assert.Empty(_runs);
        Assert.Empty(_folder.GetFiles());
    }

    [Theory]
    [InlineData("https://cdn.example.com/x.msi", true)]
    [InlineData("/moved/x.msi", true)]
    [InlineData("http://cdn.example.com/x.msi", false)]
    [InlineData("https://example.com.evil.net/x.msi", false)]
    [InlineData("https://notexample.com/x.msi", false)]
    public async Task Redirects_are_followed_only_within_the_vendors_domain(string target, bool allowed)
    {
        var installer = Installer(r => r.RequestUri!.AbsolutePath == "/fake.msi" ? Redirect(target) : File());

        var result = await installer.InstallAsync(Msi(), cancellationToken: Token);

        Assert.Equal(allowed ? InstallStatus.Finished : InstallStatus.Failed, result.Status);
        Assert.Equal(allowed ? 2 : 1, _asked.Count);
        Assert.Equal(allowed ? 1 : 0, _runs.Count);
    }

    /// <summary>GitHub answers with another host, which has the files.</summary>
    [Theory]
    [InlineData("https://files.example.net/x.msi", true)]
    [InlineData("https://other.example.net/x.msi", false)]
    public async Task The_host_of_the_vendors_files_is_allowed_too(string target, bool allowed)
    {
        var installer = Installer(r => r.RequestUri!.AbsolutePath == "/fake.msi" ? Redirect(target) : File());

        var result = await installer.InstallAsync(Msi() with { FileDomain = "files.example.net" }, cancellationToken: Token);

        Assert.Equal(allowed ? InstallStatus.Finished : InstallStatus.Failed, result.Status);
    }

    [Fact]
    public async Task Endless_redirects_and_errors_of_the_server_are_told()
    {
        var circle = await Installer(_ => Redirect("/fake.msi")).InstallAsync(Msi(), cancellationToken: Token);
        Assert.Equal("The installer could not be downloaded: The server redirected too many times.", circle.Message);

        var missing = await Installer(_ => new HttpResponseMessage(HttpStatusCode.NotFound)).InstallAsync(Msi(), cancellationToken: Token);
        Assert.Equal("files.example.com did not give the installer (HTTP 404).", missing.Message);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task Cancelling_the_download_leaves_nothing_behind()
    {
        using var cancel = new CancellationTokenSource();
        var reports = new Reports { Then = p => { if (p.Received > 0) { cancel.Cancel(); } } };

        var result = await Installer().InstallAsync(Msi(), reports, cancel.Token);

        Assert.Equal(InstallStatus.Cancelled, result.Status);
        Assert.Empty(_runs);
        Assert.Empty(_folder.GetFiles());
    }

    [Theory]
    [InlineData(0, InstallStatus.Finished)]
    [InlineData(3010, InstallStatus.RestartNeeded)]
    [InlineData(1602, InstallStatus.Cancelled)]
    [InlineData(1618, InstallStatus.Failed)]
    [InlineData(1603, InstallStatus.Failed)]
    public async Task The_exit_code_of_Windows_Installer_says_how_it_ended(int exitCode, InstallStatus expected)
    {
        var result = await Installer(exitCode: exitCode).InstallAsync(Msi(), cancellationToken: Token);

        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == InstallStatus.Failed, result.Message is not null);
    }

    [Fact]
    public async Task A_file_that_is_too_large_is_not_read_to_its_end()
    {
        var download = Msi() with { SizeInBytes = 1000 };
        var reports = new Reports();

        var result = await Installer().InstallAsync(download, reports, Token);

        Assert.Equal(InstallStatus.Failed, result.Status);
        Assert.Empty(_runs);
        Assert.Empty(_folder.GetFiles());
    }

    // Spice64/README and Spice64/bin/ngspice_con.exe, with a word of text in each.
    private static readonly byte[] Archive = Convert.FromBase64String(
        "N3q8ryccAAQWT+/HnQAAAAAAAAAiAAAAAAAAAPL3n1ABAAtub3Rlc3Byb2dyYW0AAACBMweuD87ysgwHyEN/QbH6/duItu9skp+Z4mN8Wi62TBEKHgDOXDcpevbj5VgFKsWLzUS7Iqhkn0DsC9wrVbI6WhLAlQeH0HewGnxYLgNpB2c1Ce3JLJZimaRSAvHkDJzY2lmqd9ZIdmpnw93Ic5wfZ38bz05LgGDXalUCf15/DV1pnWVCtTl9IAAAFwYQAQmAjQAHCwEAASMDAQEFXQAQAAAMgO4KAbi9mr0AAA==");

    private Task<InstallResult> InstallArchive(string programs, IProgress<InstallProgress>? progress = null, string folder = "Spice64", byte[]? content = null, string file = "fake.7z")
    {
        var bytes = content ?? Archive;
        var http = new HttpClient(new Server(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        var download = new SimulatorDownload("fake", "Fake", "Fake Inc.", "1.2", new Uri("https://files.example.com/" + file), "example.com", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))) { ArchiveFolder = folder, IsArchiveWithoutFolder = file == "fake.zip" };
        return new SimulatorInstaller(http, _folder.FullName, (_, _) => throw new InvalidOperationException("Nothing may be run."), programs).InstallAsync(download, progress, Token);
    }

    [Fact]
    public async Task An_archive_is_unpacked_to_the_programs_and_nothing_is_run()
    {
        var programs = Path.Combine(_folder.FullName, "Programs");
        var reports = new Reports();

        var result = await InstallArchive(programs, reports);

        Assert.Equal(new InstallResult(InstallStatus.Finished), result);
        Assert.Equal("program", await System.IO.File.ReadAllTextAsync(Path.Combine(programs, "Spice64", "bin", "ngspice_con.exe"), Token));
        Assert.Equal(["Spice64"], Directory.EnumerateFileSystemEntries(programs).Select(Path.GetFileName));
        Assert.Empty(_folder.GetFiles());
        Assert.Equal([InstallStage.Downloading, InstallStage.Checking, InstallStage.Unpacking], reports.All.Select(r => r.Stage).Distinct());
    }

    [Theory]
    [InlineData("tool.exe", true)]
    [InlineData("../tool.exe", false)]
    public async Task A_zip_without_a_folder_gets_one(string name, bool isGood)
    {
        using var content = new MemoryStream();
        using (var zip = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var entry = await zip.CreateEntry(name).OpenAsync(Token);
            await entry.WriteAsync("program"u8.ToArray(), Token);
        }

        var programs = Path.Combine(_folder.FullName, "Programs");
        var result = await InstallArchive(programs, folder: "Tool", content: content.ToArray(), file: "fake.zip");

        Assert.Equal(isGood ? InstallStatus.Finished : InstallStatus.Failed, result.Status);
        Assert.Equal(isGood ? [Path.Combine("Tool", "tool.exe")] : [], Directory.EnumerateFiles(programs, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(programs, f)));
    }

    [Fact]
    public async Task A_folder_that_is_there_already_is_left_alone()
    {
        var programs = Path.Combine(_folder.FullName, "Programs");
        var own = Path.Combine(Directory.CreateDirectory(Path.Combine(programs, "Spice64")).FullName, "own.txt");
        await System.IO.File.WriteAllTextAsync(own, "mine", Token);

        var result = await InstallArchive(programs);

        Assert.Equal(InstallStatus.Failed, result.Status);
        Assert.Contains("already", result.Message, StringComparison.Ordinal);
        Assert.Equal([own], Directory.EnumerateFiles(programs, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_archive_that_is_not_as_expected_leaves_nothing_behind(bool isBroken)
    {
        var programs = Path.Combine(_folder.FullName, "Programs");

        var result = await InstallArchive(programs, folder: isBroken ? "Spice64" : "Other", content: isBroken ? Content : null);

        Assert.Equal(InstallStatus.Failed, result.Status);
        Assert.NotNull(result.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(programs));
    }
}
