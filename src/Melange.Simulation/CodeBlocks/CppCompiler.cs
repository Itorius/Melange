using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Melange.Simulation.Process;

namespace Melange.Simulation.CodeBlocks;

/// <summary>
/// The C++ compiler for code blocks, a program of its own (docs/architecture/05-simulators.md, "C++ compiler"). ngspice loads what it makes as a library,
/// which not every compiler on a computer can make, so each is tried before it is used.
/// </summary>
/// <param name="host">This computer.</param>
/// <param name="configuredPath">The user's choice of a compiler; asked anew each time.</param>
public sealed partial class CppCompiler(HostEnvironment host, Func<string?>? configuredPath = null)
{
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
            _ => ["-fPIC", "-fvisibility=hidden", "-static-libgcc", "-static-libstdc++", "-Wl,-Bsymbolic"],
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
