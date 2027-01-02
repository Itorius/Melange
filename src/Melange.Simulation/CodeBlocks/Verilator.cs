using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Simulation.Process;

namespace Melange.Simulation.CodeBlocks;

/// <summary>
/// Verilator, which turns Verilog into C++ for the compiler of code blocks (docs/architecture/05-simulators.md, "Verilator"). Its program is started
/// without the Perl script around it.
/// </summary>
/// <param name="host">This computer.</param>
/// <param name="configuredPath">The user's choice of a Verilator; asked anew each time.</param>
public sealed partial class Verilator(HostEnvironment host, Func<string?>? configuredPath = null)
{
    /// <summary>The first version that knows all of <see cref="Arguments"/>.</summary>
    private const int FirstMajor = 5;

    // The first start after an installation is slow, as a virus scanner reads the program then.
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    private const string TrialSource = "trial.v";
    private const string TrialClass = "Trial";

    private const string Trial = """
        module trial #(parameter WIDTH = 4) (input clk, output reg [WIDTH-1:0] q);
          always @(posedge clk) q <= q + 1'b1;
        endmodule
        """;

    private readonly ConcurrentDictionary<(string Path, DateTime Changed), SimulatorInstallation> _tried = new();

    /// <summary>
    /// The Verilator to use, tried; null when there is none. It is the one from the settings when it is there, else the first that works. When none works it
    /// is the first, with its <see cref="SimulatorInstallation.Problem"/>.
    /// </summary>
    public async Task<SimulatorInstallation?> DetectAsync(CancellationToken cancellationToken = default)
    {
        SimulatorInstallation? broken = null;
        foreach (var found in VerilatorLocator.Find(host, configuredPath?.Invoke()))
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

    /// <summary>The arguments that turn Verilog files into C++ in the folder they are in.</summary>
    /// <param name="sources">The files, by names without a folder.</param>
    /// <param name="module">The module that is the block.</param>
    /// <param name="className">The C++ class for it.</param>
    /// <param name="settings">What its parameters are, as <c>WIDTH=8</c>.</param>
    public static IReadOnlyList<string> Arguments(IEnumerable<string> sources, string module, string className, IEnumerable<string>? settings = null) =>
    [
        // The state of what it makes can be saved, as ngspice takes steps back.
        "--cc", "--savable", "--top-module", module, "--prefix", className, "--Mdir", ".", "--output-split", "0",

        // Its advice on style is not for a run. A delay has no meaning in a block: in "q <= #1 d" it is left out, as synthesis does, but one that waits is a mistake.
        "--no-timing", "-Wno-fatal", "-Wno-lint", "-Wno-style", "-Werror-STMTDLY",

        // For $time, where the source does not say it.
        "--timescale", "1ns/1ps", "--relative-includes",
        .. (settings ?? []).Select(s => "-G" + s), .. sources.Select(s => "./" + s),
    ];

    /// <summary>
    /// What the C++ compiler has to be told for what Verilator writes: where its library is, and that time comes from its context. Without that it looks for
    /// a function of the program, which MinGW does not allow to be missing.
    /// </summary>
    public static IReadOnlyList<string> CompilerArguments(string root) => ["-DVL_TIME_CONTEXT", $"-I{root}/include"];

    /// <summary>The folder with the library of a Verilator; null when it is not there, which is a <see cref="SimulatorInstallation.Problem"/>.</summary>
    internal string? RootOf(SimulatorInstallation verilator) => VerilatorLocator.RootOf(host, verilator.Executable);

    /// <summary>Turns Verilog files into C++ in the folder they are in; gives what is wrong with them.</summary>
    /// <param name="verilator">One that <see cref="DetectAsync"/> gave.</param>
    /// <param name="arguments">Those of <see cref="Arguments"/>.</param>
    /// <param name="work">The folder.</param>
    /// <param name="cancellationToken">Stops it.</param>
    internal async Task<IReadOnlyList<CompilerError>> TranslateAsync(SimulatorInstallation verilator, IReadOnlyList<string> arguments, string work, CancellationToken cancellationToken)
    {
        var (result, lines) = await StartAsync(verilator.Executable, arguments, work, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result is { ExitCode: 0, TimedOut: false } ? []
            : result.TimedOut ? [new CompilerError(null, 0, $"Verilator did not finish within {Timeout.TotalSeconds:0} seconds.")]
            : ErrorsIn(lines) is { Count: > 0 } errors ? errors
            : [new CompilerError(null, 0, $"Verilator failed: {CppCompiler.MistakeIn(lines) ?? $"it stopped with code {result.ExitCode}"}")];
    }

    /// <summary>The mistakes in what Verilator writes: <c>%Error-KIND: file:line:column: what</c>.</summary>
    internal static IReadOnlyList<CompilerError> ErrorsIn(IReadOnlyList<string> lines) =>
    [
        .. lines.Select(l => ErrorLine().Match(l)).Where(m => m.Success && !m.Groups["what"].Value.StartsWith("Exiting due to", StringComparison.Ordinal))
            .Select(m => new CompilerError(
                m.Groups["file"].Success ? CppCompiler.FileName(m.Groups["file"].Value) : null,
                m.Groups["line"].Success ? int.Parse(m.Groups["line"].ValueSpan, CultureInfo.InvariantCulture) : 0,
                m.Groups["kind"].Value is "STMTDLY" or "NOTIMING" ? "Nothing in a block can wait for a time or an event. Use an input as the clock." : m.Groups["what"].Value))
            .Distinct().Take(MaxErrors),
    ];

    private const int MaxErrors = 20;

    [GeneratedRegex(@"\A%Error(?:-(?<kind>\w+))?: (?:(?<file>[^:]+(?:\.\w+)):(?<line>\d{1,9}):(?:\d+:)? )?(?<what>.+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    private async Task<SimulatorInstallation> TryAsync(SimulatorInstallation found, CancellationToken cancellationToken)
    {
        var key = (found.Executable, File.Exists(found.Executable) ? File.GetLastWriteTimeUtc(found.Executable) : default);
        if (!_tried.TryGetValue(key, out var tried))
        {
            string? version = null, problem;
            try
            {
                version = VersionIn(await StartAsync(found.Executable, ["--version"], Path.GetTempPath(), cancellationToken).ConfigureAwait(false) is ({ ExitCode: 0 }, var lines) ? lines : []);
                problem = version is null ? "it does not answer like Verilator."
                    : int.Parse(version.Split('.')[0], CultureInfo.InvariantCulture) < FirstMajor ? $"it is too old. Blocks need version {FirstMajor} or later."
                    : await ProblemOfAsync(found.Executable, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Why a Verilator cannot be used, in words that end a sentence; null when it can.</summary>
    private async Task<string?> ProblemOfAsync(string verilator, CancellationToken cancellationToken)
    {
        if (VerilatorLocator.RootOf(host, verilator) is null)
        {
            return "its folder include, which comes with it, is not beside it.";
        }

        var work = Directory.CreateTempSubdirectory("melange-verilator-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(work, TrialSource), Trial, cancellationToken).ConfigureAwait(false);
            var (result, lines) = await StartAsync(verilator, Arguments([TrialSource], "trial", TrialClass), work, cancellationToken).ConfigureAwait(false);
            return result.TimedOut ? $"it did not finish a small module within {Timeout.TotalSeconds:0} seconds."
                : result.ExitCode == 0 && File.Exists(Path.Combine(work, TrialClass + ".h")) ? null
                : $"it could not read a small module: {CppCompiler.MistakeIn(lines) ?? $"it stopped with code {result.ExitCode}"}";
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

    /// <summary>The version in <c>Verilator 5.020 2024-01-01 rev (Debian 5.020-1)</c>.</summary>
    internal static string? VersionIn(IReadOnlyList<string> lines) =>
        lines.Count > 0 && VersionNumber().Match(lines[0]) is { Success: true } match ? match.Groups["version"].Value : null;

    private async Task<(ProcessResult Result, List<string> Lines)> StartAsync(string verilator, IReadOnlyList<string> arguments, string work, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        var environment = new Dictionary<string, string>
        {
            // Its libraries, where it has any, are beside it.
            ["PATH"] = Path.GetDirectoryName(verilator) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
            ["LC_ALL"] = "C",
        };
        if (VerilatorLocator.RootOf(host, verilator) is { } root)
        {
            environment["VERILATOR_ROOT"] = root;
        }

        var result = await ProcessRunner.RunAsync(verilator, arguments, work, line =>
        {
            lines.Add(line.Text);
            return ValueTask.CompletedTask;
        }, Timeout, null, cancellationToken, environment).ConfigureAwait(false);
        return (result, lines);
    }

    [GeneratedRegex(@"\AVerilator (?<version>\d+\.\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionNumber();
}
