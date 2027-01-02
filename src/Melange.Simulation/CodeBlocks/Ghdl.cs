using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Melange.Simulation.Process;

namespace Melange.Simulation.CodeBlocks;

/// <summary>
/// GHDL, which turns VHDL into Verilog (docs/architecture/05-simulators.md, "GHDL"). Only VHDL that could become hardware can be turned into it.
/// </summary>
/// <param name="host">This computer.</param>
/// <param name="configuredPath">The user's choice of a GHDL; asked anew each time.</param>
public sealed partial class Ghdl(HostEnvironment host, Func<string?>? configuredPath = null)
{
    // The first start after an installation is slow, as a virus scanner reads the program then.
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    private const string TrialSource = "trial.vhd";
    private const string TrialEntity = "trial";

    // Has to find the libraries that come with it.
    private const string Trial = """
        library ieee;
        use ieee.std_logic_1164.all;
        use ieee.numeric_std.all;

        entity trial is
          generic (WIDTH : positive := 4);
          port (clk : in std_logic; q : out std_logic_vector(WIDTH - 1 downto 0));
        end entity;

        architecture rtl of trial is
          signal count : unsigned(WIDTH - 1 downto 0) := (others => '0');
        begin
          count <= count + 1 when rising_edge(clk);
          q <= std_logic_vector(count);
        end architecture;
        """;

    private readonly ConcurrentDictionary<(string Path, DateTime Changed), SimulatorInstallation> _tried = new();

    /// <summary>
    /// The GHDL to use, tried; null when there is none. It is the one from the settings when it is there, else the first that works. When none works it is
    /// the first, with its <see cref="SimulatorInstallation.Problem"/>.
    /// </summary>
    public async Task<SimulatorInstallation?> DetectAsync(CancellationToken cancellationToken = default)
    {
        SimulatorInstallation? broken = null;
        foreach (var found in GhdlLocator.Find(host, configuredPath?.Invoke()))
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

    /// <summary>The arguments that turn VHDL files into Verilog, which GHDL writes to its output.</summary>
    /// <param name="sources">The files in the order they need each other, by names without a folder.</param>
    /// <param name="entity">The entity that is the block.</param>
    /// <param name="settings">What its generics are, as <c>WIDTH=8</c>.</param>
    public static IReadOnlyList<string> Arguments(IEnumerable<string> sources, string entity, IEnumerable<string>? settings = null) =>
    [
        // Much VHDL still uses the packages of Synopsys, such as std_logic_unsigned.
        "synth", "--std=08", "-fsynopsys", "--out=verilog",
        .. (settings ?? []).Select(s => "-g" + s), .. sources, "-e", entity,
    ];

    /// <summary>The version in <c>GHDL 4.1.0 (Ubuntu 4.1.0+dfsg-0ubuntu2.1) [Dunoon edition]</c>.</summary>
    internal static string? VersionIn(IReadOnlyList<string> lines) =>
        lines.Count > 0 && VersionNumber().Match(lines[0]) is { Success: true } match ? match.Groups["version"].Value : null;

    private async Task<SimulatorInstallation> TryAsync(SimulatorInstallation found, CancellationToken cancellationToken)
    {
        var key = (found.Executable, File.Exists(found.Executable) ? File.GetLastWriteTimeUtc(found.Executable) : default);
        if (!_tried.TryGetValue(key, out var tried))
        {
            string? version = null, problem;
            try
            {
                version = VersionIn(await StartAsync(found.Executable, ["--version"], Path.GetTempPath(), cancellationToken).ConfigureAwait(false) is ({ ExitCode: 0 }, var lines, _) ? lines : []);
                problem = version is null ? "it does not answer like GHDL." : await ProblemOfAsync(found.Executable, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Why a GHDL cannot be used, in words that end a sentence; null when it can. Old ones, and some builds, cannot write Verilog.</summary>
    private static async Task<string?> ProblemOfAsync(string ghdl, CancellationToken cancellationToken)
    {
        var work = Directory.CreateTempSubdirectory("melange-ghdl-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(work, TrialSource), Trial, cancellationToken).ConfigureAwait(false);
            var (result, output, errors) = await StartAsync(ghdl, Arguments([TrialSource], TrialEntity, ["WIDTH=5"]), work, cancellationToken).ConfigureAwait(false);
            return result.TimedOut ? $"it did not finish a small entity within {Timeout.TotalSeconds:0} seconds."
                : result.ExitCode == 0 && output.Exists(l => l.StartsWith("module " + TrialEntity, StringComparison.Ordinal)) ? null
                : $"it could not turn a small entity into Verilog: {CppCompiler.MistakeIn(errors) ?? $"it stopped with code {result.ExitCode}"}";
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

    private static async Task<(ProcessResult Result, List<string> Output, List<string> Errors)> StartAsync(string ghdl, IReadOnlyList<string> arguments, string work, CancellationToken cancellationToken)
    {
        var (output, errors) = (new List<string>(), new List<string>());
        var environment = new Dictionary<string, string>
        {
            // Its libraries, where it has any, are beside it.
            ["PATH"] = Path.GetDirectoryName(ghdl) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
            ["LC_ALL"] = "C",
        };
        var result = await ProcessRunner.RunAsync(ghdl, arguments, work, line =>
        {
            (line.IsError ? errors : output).Add(line.Text);
            return ValueTask.CompletedTask;
        }, Timeout, null, cancellationToken, environment).ConfigureAwait(false);
        return (result, output, errors);
    }

    [GeneratedRegex(@"\AGHDL (?<version>\d+\.\d+(?:\.\d+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionNumber();
}
