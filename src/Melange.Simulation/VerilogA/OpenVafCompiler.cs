using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Melange.Library.VerilogA;
using Melange.Simulation.Process;

namespace Melange.Simulation.VerilogA;

/// <summary>A mistake the compiler found.</summary>
/// <param name="File">The file it is in, by its name in the model; null when the compiler does not say.</param>
/// <param name="Line">The line, from 1; 0 when the compiler does not say.</param>
/// <param name="Message">What is wrong.</param>
public sealed record VerilogAError(string? File, int Line, string Message)
{
    public override string ToString() => File is null ? Message : $"{File}:{Line.ToString(CultureInfo.InvariantCulture)}: {Message}";
}

/// <summary>What compiling a model gave.</summary>
/// <param name="Path">The compiled model; null when there is none.</param>
/// <param name="Errors">Why not.</param>
public sealed record VerilogABuild(string? Path, IReadOnlyList<VerilogAError> Errors);

/// <summary>
/// Compiles Verilog-A models with OpenVAF, which is a program of its own (docs/architecture/05-simulators.md, "Verilog-A models"). A compiled model is
/// kept in a folder of this user, never in a project: who sends a project must not be able to put native code there. A model is compiled again when
/// its source or the compiler changes.
/// </summary>
/// <param name="host">This computer.</param>
/// <param name="folder">Where compiled models are kept.</param>
/// <param name="configuredPath">The user's choice of OpenVAF; asked anew each time.</param>
public sealed partial class OpenVafCompiler(HostEnvironment host, string folder, Func<string?>? configuredPath = null)
{
    private const string Output = "model" + OsdiFile.Extension;
    private const int MaxErrors = 20;

    // STATUS_DLL_NOT_FOUND.
    private const int LibraryMissing = unchecked((int)0xC0000135);

    // The largest published models take a few seconds.
    private static readonly TimeSpan CompileTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KeptUnused = TimeSpan.FromDays(60);

    private readonly ConcurrentDictionary<(string Path, DateTime Changed), string?> _versions = new();

    /// <summary>Finds OpenVAF on this computer, the one to use first.</summary>
    public async Task<IReadOnlyList<SimulatorInstallation>> DetectAsync(CancellationToken cancellationToken = default)
    {
        var found = OpenVafLocator.Find(host, configuredPath?.Invoke());
        return await Task.WhenAll(found.Select(async i => i with { Version = await VersionOfAsync(i.Executable, cancellationToken).ConfigureAwait(false) })).ConfigureAwait(false);
    }

    /// <summary>The compiled form of a model with its source, made now when there is none yet.</summary>
    /// <param name="model">The model.</param>
    /// <param name="onCompile">Told when it really has to compile, which takes a while.</param>
    /// <param name="cancellationToken">Stops the compiler.</param>
    public async Task<VerilogABuild> CompileAsync(VerilogAModel model, Func<ValueTask>? onCompile = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (OpenVafLocator.Find(host, configuredPath?.Invoke()) is not [var compiler, ..])
        {
            return Failed("OpenVAF, which compiles Verilog-A models, is not installed. Get it in Settings under Simulators.");
        }

        var files = model.FilesToCompile();
        try
        {
            var built = Path.Combine(folder, await KeyOfAsync(files, compiler.Executable, cancellationToken).ConfigureAwait(false) + OsdiFile.Extension);
            if (File.Exists(built))
            {
                File.SetLastWriteTimeUtc(built, DateTime.UtcNow);
                return new VerilogABuild(built, []);
            }

            if (onCompile is not null)
            {
                await onCompile().ConfigureAwait(false);
            }

            Directory.CreateDirectory(folder);
            CleanUp();
            var work = Directory.CreateDirectory(Path.Combine(folder, $"build-{Guid.NewGuid():N}")).FullName;
            try
            {
                foreach (var file in files)
                {
                    var path = Path.Combine(work, file.Name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllTextAsync(path, file.Text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
                }

                var errors = await RunAsync(compiler.Executable, files[0].Name, work, cancellationToken).ConfigureAwait(false);
                if (errors.Count > 0)
                {
                    return new VerilogABuild(null, errors);
                }

                File.Move(Path.Combine(work, Output), built, overwrite: true);
                return new VerilogABuild(built, []);
            }
            finally
            {
                Delete(work);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Failed($"OpenVAF could not compile {files[0].Name}: {e.Message}");
        }
    }

    private static VerilogABuild Failed(string message) => new(null, [new VerilogAError(null, 0, message)]);

    private async Task<IReadOnlyList<VerilogAError>> RunAsync(string compiler, string file, string work, CancellationToken cancellationToken)
    {
        var (result, lines) = await StartAsync([], null).ConfigureAwait(false);

        // On Windows it links with Visual Studio's tools. Those are often missing, and gcc can do it too. Without a linker it still ends with code 0.
        if (!File.Exists(Path.Combine(work, Output)) && IsLinkProblem(lines) && host.Os == HostOs.Windows)
        {
            if (OpenVafLocator.FindGcc(host) is not { } gcc || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            {
                return [new VerilogAError(null, 0, "OpenVAF needs a linker on Windows, and found none. Install w64devkit (github.com/skeeto/w64devkit) to C:\\w64devkit, or the C++ build tools of Visual Studio.")];
            }

            // MSYSTEM makes it call gcc.
            (result, lines) = await StartAsync(["--target", "x86_64-pc-windows-gnu"], new Dictionary<string, string>
            {
                ["MSYSTEM"] = "MINGW64",
                ["PATH"] = Path.GetDirectoryName(gcc) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
            }).ConfigureAwait(false);
        }

        if (result is { ExitCode: 0 } && File.Exists(Path.Combine(work, Output)))
        {
            return [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result.TimedOut ? [new VerilogAError(null, 0, $"OpenVAF did not finish {file} within {CompileTimeout.TotalMinutes:0} minutes.")]
            : result.ExitCode == LibraryMissing && host.Os == HostOs.Windows ? [new VerilogAError(null, 0, "OpenVAF did not start, as a library of Windows is missing. Install the Visual C++ Redistributable (x64) from Microsoft.")]
            : IsLinkProblem(lines) ? [new VerilogAError(null, 0, host.Os == HostOs.Linux
                ? "OpenVAF could not link the model. It needs the program ld, which is in the package binutils."
                : $"OpenVAF could not link the model: {(lines.LastOrDefault(l => !l.StartsWith("error:", StringComparison.Ordinal) && l.Trim().Length > 0) ?? lines.First(l => l.StartsWith("error:", StringComparison.Ordinal))).Trim()}")]
            : ErrorsIn(lines, work) is { Count: > 0 } errors ? errors
            : [new VerilogAError(null, 0, $"OpenVAF could not compile {file}: {lines.LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? $"it stopped with code {result.ExitCode}"}")];

        async Task<(ProcessResult, List<string>)> StartAsync(string[] options, IReadOnlyDictionary<string, string>? environment)
        {
            var lines = new List<string>();
            var result = await ProcessRunner.RunAsync(compiler, [.. options, "-o", Output, file], work, line =>
            {
                lines.Add(Style().Replace(line.Text, ""));
                return ValueTask.CompletedTask;
            }, CompileTimeout, null, cancellationToken, environment).ConfigureAwait(false);
            return (result, lines);
        }
    }

    private static bool IsLinkProblem(IEnumerable<string> lines) => lines.Any(l => l.StartsWith("error: linking failed", StringComparison.Ordinal) || l.StartsWith("error: linker not found", StringComparison.Ordinal));

    /// <summary>The mistakes in what OpenVAF writes: <c>error: what</c>, and below it <c>--> file:line:column</c>.</summary>
    internal static IReadOnlyList<VerilogAError> ErrorsIn(IReadOnlyList<string> lines, string work)
    {
        var errors = new List<VerilogAError>();
        for (var i = 0; i < lines.Count && errors.Count < MaxErrors; i++)
        {
            if (ErrorLine().Match(lines[i]) is not { Success: true } error || error.Groups[1].Value.StartsWith("could not compile", StringComparison.Ordinal) || error.Groups[1].Value.StartsWith("failed to compile", StringComparison.Ordinal))
            {
                continue;
            }

            var place = lines.Skip(i + 1).TakeWhile(l => !ErrorLine().IsMatch(l) && !l.StartsWith("warning", StringComparison.Ordinal)).Select(l => PlaceLine().Match(l)).FirstOrDefault(m => m.Success);
            var file = place?.Groups[1].Value.Replace('\\', '/');
            var folder = work.Replace('\\', '/') + "/";
            if (file?.LastIndexOf(folder, StringComparison.OrdinalIgnoreCase) is >= 0 and var at)
            {
                file = file[(at + folder.Length)..];
            }

            errors.Add(new VerilogAError(file, place is null ? 0 : int.Parse(place.Groups[2].ValueSpan, CultureInfo.InvariantCulture), error.Groups[1].Value));
        }

        return errors;
    }

    private async Task<string> KeyOfAsync(IEnumerable<VerilogAFile> files, string compiler, CancellationToken cancellationToken)
    {
        var info = new FileInfo(compiler);
        var version = await VersionOfAsync(compiler, cancellationToken).ConfigureAwait(false);
        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"{version} {info.Length} {info.LastWriteTimeUtc.Ticks} {host.Os} {RuntimeInformation.ProcessArchitecture}\n");
        foreach (var file in files)
        {
            text.Append(CultureInfo.InvariantCulture, $"{file.Name.Length} {file.Name} {file.Text.Length} {file.Text}\n");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private async Task<string?> VersionOfAsync(string compiler, CancellationToken cancellationToken)
    {
        var key = (compiler, File.Exists(compiler) ? File.GetLastWriteTimeUtc(compiler) : default);
        if (_versions.TryGetValue(key, out var known))
        {
            return known;
        }

        string? version = null;
        try
        {
            await ProcessRunner.RunAsync(compiler, ["--version"], Path.GetTempPath(), line =>
            {
                version ??= VersionLine().Match(line.Text) is { Success: true } match ? match.Groups[1].Value : null;
                return ValueTask.CompletedTask;
            }, VersionTimeout, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Compiling says what is wrong with it.
        }

        cancellationToken.ThrowIfCancellationRequested();
        return _versions[key] = version;
    }

    /// <summary>Deletes models that no run has used for long, and what a compiler that was killed left.</summary>
    private void CleanUp()
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*" + OsdiFile.Extension).Where(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > KeptUnused).ToList())
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The next time.
            }
        }

        foreach (var left in Directory.EnumerateDirectories(folder, "build-*").Where(d => DateTime.UtcNow - Directory.GetCreationTimeUtc(d) > TimeSpan.FromDays(1)).ToList())
        {
            Delete(left);
        }
    }

    private static void Delete(string work)
    {
        try
        {
            Directory.Delete(work, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // CleanUp does it later.
        }
    }

    [GeneratedRegex(@"\x1b\[[0-9;]*m", RegexOptions.CultureInvariant)]
    private static partial Regex Style();

    [GeneratedRegex(@"\Aerror(?:\[\w+\])?: (.+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"\A\s*--> (.+?):(\d{1,9})(?::\d+)?\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceLine();

    [GeneratedRegex(@"\Aopenvaf\S*\s+(\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionLine();
}
