using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Melange.Core;
using Melange.Library.CodeBlocks;
using Melange.Simulation.Process;

namespace Melange.Simulation.CodeBlocks;

/// <summary>
/// The C++ compiler for code blocks, a program of its own (docs/architecture/05-simulators.md, "C++ compiler"). ngspice loads what it makes as a library,
/// which not every compiler on a computer can make, so each is tried before it is used.
/// </summary>
/// <param name="host">This computer.</param>
/// <param name="configuredPath">The user's choice of a compiler; asked anew each time.</param>
/// <param name="folder">Where the libraries of code blocks are kept; a temporary folder when null.</param>
public sealed partial class CppCompiler(HostEnvironment host, Func<string?>? configuredPath = null, string? folder = null)
{
    private const int MaxErrors = 20;

    private readonly BuildCache _cache = new(folder ?? Path.Combine(Path.GetTempPath(), "melange-code"), ".so");
    private readonly BuildCache _objects = new(folder ?? Path.Combine(Path.GetTempPath(), "melange-code"), ".o");

    /// <summary>The library of a code block, made now when there is none yet.</summary>
    /// <param name="block">The block.</param>
    /// <param name="onCompile">Told when it really has to compile, which takes a second or a few.</param>
    /// <param name="cancellationToken">Stops the compiler.</param>
    public Task<CompilerBuild> CompileAsync(CodeBlock block, Func<ValueTask>? onCompile = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        return BuildAsync(_cache, new(block.File, block.FilesToCompile(), "", LibraryArguments(CodeBlock.EntryName)), onCompile, cancellationToken);
    }

    /// <summary>Something to build, for other languages that become C++.</summary>
    /// <param name="Name">What messages call it.</param>
    /// <param name="Files">The files it is made of.</param>
    /// <param name="Settings">What else the result depends on.</param>
    /// <param name="Arguments">The arguments of the compiler.</param>
    /// <param name="Prepare">Writes more files into the folder with the files; gives what is wrong.</param>
    internal sealed record Job(string Name, IReadOnlyList<CodeFile> Files, string Settings, IReadOnlyList<string> Arguments, Func<string, Task<IReadOnlyList<CompilerError>>>? Prepare = null);

    /// <summary>The library that a job makes.</summary>
    internal Task<CompilerBuild> BuildLibraryAsync(Job job, Func<ValueTask>? onCompile, CancellationToken cancellationToken) => BuildAsync(_cache, job, onCompile, cancellationToken);

    /// <summary>The object file that a job makes, which several libraries need.</summary>
    internal Task<CompilerBuild> BuildObjectAsync(Job job, CancellationToken cancellationToken) => BuildAsync(_objects, job, null, cancellationToken);

    /// <summary>The arguments for a library. Names are without a folder, as the linker of MinGW cannot read every letter.</summary>
    internal IReadOnlyList<string> LibraryArguments(params IReadOnlyList<string> sources) => ["-I.", "-w", .. Arguments(host.Os, sources, _cache.Output)];

    /// <summary>The arguments for an object file.</summary>
    internal IReadOnlyList<string> ObjectArguments(string source) => ["-I.", "-w", "-std=c++17", "-O2", "-c", .. host.Os == HostOs.Windows ? Array.Empty<string>() : ["-fPIC", "-fvisibility=hidden"], source, "-o", _objects.Output];

    private async Task<CompilerBuild> BuildAsync(BuildCache cache, Job job, Func<ValueTask>? onCompile, CancellationToken cancellationToken)
    {
        if (await DetectAsync(cancellationToken).ConfigureAwait(false) is not { } compiler)
        {
            return CompilerBuild.Failed(MissingCompiler);
        }

        if (compiler.Problem is { } unusable)
        {
            return CompilerBuild.Failed($"The C++ compiler {compiler.Executable} can't be used: {unusable}");
        }

        try
        {
            return await cache.GetAsync(job.Files, compiler.Executable, $"{compiler.Version} {string.Join(' ', job.Arguments)} {job.Settings}".TrimEnd(), onCompile, RunAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return CompilerBuild.Failed($"{job.Name} could not be compiled: {e.Message}");
        }

        async Task<IReadOnlyList<CompilerError>> RunAsync(string work)
        {
            if (job.Prepare is not null && await job.Prepare(work).ConfigureAwait(false) is { Count: > 0 } wrong)
            {
                return wrong;
            }

            var (result, lines) = await StartAsync(compiler.Executable, job.Arguments, work, CompileTimeout, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return result is { ExitCode: 0, TimedOut: false } && File.Exists(Path.Combine(work, cache.Output)) ? []
                : result.TimedOut ? [new CompilerError(null, 0, $"The compiler did not finish {job.Name} within {CompileTimeout.TotalSeconds:0} seconds.")]
                : ErrorsIn(lines) is { Count: > 0 } errors ? errors
                : [new CompilerError(null, 0, $"{job.Name} could not be compiled: {MistakeIn(lines) ?? $"the compiler stopped with code {result.ExitCode}"}")];
        }
    }

    /// <summary>What is said where there is no compiler.</summary>
    public const string MissingCompiler = "Code blocks need a C++ compiler, and this computer has none. Get it in Settings under Simulators.";

    /// <summary>The mistakes in what g++ and clang++ write: <c>file:line:column: error: what</c>.</summary>
    internal static IReadOnlyList<CompilerError> ErrorsIn(IReadOnlyList<string> lines) =>
    [
        .. lines.Select(l => ErrorLine().Match(l)).Where(m => m.Success)
            .Select(m => new CompilerError(FileName(m.Groups["file"].Value), int.Parse(m.Groups["line"].ValueSpan, CultureInfo.InvariantCulture), m.Groups["what"].Value))
            .Concat(lines.Select(l => MissingFunction().Match(l)).Where(m => m.Success).Select(m => new CompilerError(null, 0, $"{m.Groups["what"].Value} is declared, but it is not in the source.")))
            .Distinct().Take(MaxErrors),
    ];

    internal static string FileName(string path) => path.Replace('\\', '/') is ['.', '/', .. var name] ? name : path.Replace('\\', '/');

    [GeneratedRegex(@"\A(?<file>.+?):(?<line>\d{1,9})(?::\d+)?: (?:fatal )?error: (?<what>.+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"undefined reference to [`'](?<what>.+)'", RegexOptions.CultureInvariant)]
    private static partial Regex MissingFunction();

    // The first start after an installation is slow, as a virus scanner reads the compiler then.
    private static readonly TimeSpan CompileTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(20);

    private const string TrialSource = "trial.cpp";
    private const string TrialOutput = "trial.out";

    /// <summary>Uses the standard library, which a compiler can lack.</summary>
    private const string Trial = """
        #include <cmath>
        #include <string>
        #include <vector>

        #ifdef _WIN32
        #define EXPORT __declspec(dllexport)
        #else
        #define EXPORT __attribute__((visibility("default")))
        #endif

        extern "C" EXPORT int Trial(int n)
        {
            std::vector<std::string> names(n, "x");
            return static_cast<int>(names.size() + std::lround(std::sqrt(4.0)));
        }
        """;

    private readonly ConcurrentDictionary<(string Path, DateTime Changed), SimulatorInstallation> _tried = new();

    /// <summary>
    /// The compiler to use, tried; null when there is none. It is the one from the settings when it is there, else the first that works. When none works it
    /// is the first, with its <see cref="SimulatorInstallation.Problem"/>.
    /// </summary>
    public async Task<SimulatorInstallation?> DetectAsync(CancellationToken cancellationToken = default)
    {
        SimulatorInstallation? broken = null;
        foreach (var found in CppLocator.Find(host, configuredPath?.Invoke()))
        {
            var tried = await TryAsync(found, cancellationToken).ConfigureAwait(false);
            if (tried.Problem is null || found.Source == CppLocator.ConfiguredSource)
            {
                return tried;
            }

            broken ??= tried;
        }

        return broken;
    }

    /// <summary>
    /// The arguments that make a library for ngspice of C++ sources. The compiler's own libraries go into it, as ngspice does not find them. Every
    /// library has the same names in it, and on Linux each would use those of the first one without <c>-Bsymbolic</c>.
    /// </summary>
    public static IReadOnlyList<string> Arguments(HostOs os, IEnumerable<string> sources, string output) =>
    [
        "-std=c++17", "-O2", "-shared",
        .. os switch
        {
            HostOs.Windows => new[] { "-static", "-s" },
            HostOs.MacOS => ["-fPIC", "-fvisibility=hidden"],
            _ => ["-fPIC", "-fvisibility=hidden", "-static-libgcc", "-static-libstdc++", "-Wl,-Bsymbolic", "-Wl,--no-undefined"],
        },
        .. sources, "-o", output,
    ];

    private async Task<SimulatorInstallation> TryAsync(SimulatorInstallation found, CancellationToken cancellationToken)
    {
        var key = (found.Executable, File.Exists(found.Executable) ? File.GetLastWriteTimeUtc(found.Executable) : default);
        if (!_tried.TryGetValue(key, out var tried))
        {
            string? version = null, problem;
            try
            {
                version = VersionIn(await StartAsync(found.Executable, ["--version"], Path.GetTempPath(), VersionTimeout, cancellationToken).ConfigureAwait(false) is ({ ExitCode: 0 }, var lines) ? lines : []);
                problem = version is null ? "it does not answer like g++ or clang++." : await ProblemOfAsync(found.Executable, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                problem = e.Message;
            }

            cancellationToken.ThrowIfCancellationRequested();
            tried = found with { Version = version, Problem = problem };
            _tried[key] = tried;
        }

        return tried with { Source = found.Source };
    }

    /// <summary>Why ngspice cannot use what a compiler makes, in words that end a sentence; null when it can.</summary>
    private async Task<string?> ProblemOfAsync(string compiler, CancellationToken cancellationToken)
    {
        if (host.Os == HostOs.Windows)
        {
            var (_, target) = await StartAsync(compiler, ["-dumpmachine"], Path.GetTempPath(), VersionTimeout, cancellationToken).ConfigureAwait(false);
            if (ProblemOfTarget(target.FirstOrDefault()?.Trim() ?? "") is { } problem)
            {
                return problem;
            }
        }

        var work = Directory.CreateTempSubdirectory("melange-cpp-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(work, TrialSource), Trial, cancellationToken).ConfigureAwait(false);
            var (result, lines) = await StartAsync(compiler, Arguments(host.Os, [TrialSource], TrialOutput), work, CompileTimeout, cancellationToken).ConfigureAwait(false);
            return result.TimedOut ? $"it did not finish a small library within {CompileTimeout.TotalSeconds:0} seconds."
                : result.ExitCode == 0 && File.Exists(Path.Combine(work, TrialOutput)) ? null
                : host.Os == HostOs.Windows && HasLettersWindowsLacks(compiler) ? "its linker cannot read the name of its folder, which has letters that are not in the language Windows is set to. Move it to a folder such as C:\\w64devkit."
                : $"it could not make a small library: {MistakeIn(lines) ?? $"it stopped with code {result.ExitCode}"}";
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A scanner can hold it; the system empties the folder.
            }
        }
    }

    /// <summary>The line that says most. What collect2 writes only says that the linker, whose lines are before it, failed.</summary>
    internal static string? MistakeIn(IReadOnlyList<string> lines) =>
        (lines.FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("collect2", StringComparison.Ordinal)) ?? lines.FirstOrDefault(l => l.Trim().Length > 0))?.Trim();

    /// <summary>Whether a path cannot be written in the code page of Windows, which the linker of MinGW works with.</summary>
    private static bool HasLettersWindowsLacks(string path)
    {
        try
        {
            CodePagesEncodingProvider.Instance.GetEncoding(0, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)?.GetByteCount(path);
            return false;
        }
        catch (EncoderFallbackException)
        {
            return true;
        }
    }

    /// <summary>Why a compiler for <paramref name="target"/> is of no use on Windows, where ngspice is a 64-bit program without Cygwin.</summary>
    internal static string? ProblemOfTarget(string target) =>
        !target.StartsWith("x86_64", StringComparison.Ordinal) ? $"it makes programs for {(target.Length == 0 ? "an unknown system" : target)}, and ngspice needs 64-bit ones (x86_64)."
        : !target.Contains("mingw", StringComparison.Ordinal) && !target.Contains("windows-gnu", StringComparison.Ordinal) ? $"it makes programs for {target}, and ngspice needs those of MinGW."
        : null;

    /// <summary>The version in what <c>--version</c> writes, whose first line has names and packages in parentheses too.</summary>
    internal static string? VersionIn(IReadOnlyList<string> lines) =>
        lines.Count > 0 && (lines[0].Contains("g++", StringComparison.Ordinal) || lines[0].Contains("clang", StringComparison.Ordinal) || lines[0].Contains("GCC", StringComparison.Ordinal))
        && VersionNumber().Match(Parentheses().Replace(lines[0], "")) is { Success: true } match ? match.Value : null;

    private static async Task<(ProcessResult Result, List<string> Lines)> StartAsync(string compiler, IReadOnlyList<string> arguments, string work, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        var result = await ProcessRunner.RunAsync(compiler, arguments, work, line =>
        {
            lines.Add(line.Text);
            return ValueTask.CompletedTask;
        }, timeout, null, cancellationToken, new Dictionary<string, string>
        {
            // The programs that it starts find their libraries beside it only this way. Messages in English, without colours.
            ["PATH"] = Path.GetDirectoryName(compiler) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
            ["LC_ALL"] = "C",
        }).ConfigureAwait(false);
        return (result, lines);
    }

    [GeneratedRegex(@"\([^()]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex Parentheses();

    [GeneratedRegex(@"\d+(\.\d+)+", RegexOptions.CultureInvariant)]
    private static partial Regex VersionNumber();
}
