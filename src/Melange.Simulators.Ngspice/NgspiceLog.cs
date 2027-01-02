using System.Globalization;
using System.Text.RegularExpressions;
using Melange.Core.Diagnostics;
using Melange.Netlist;
using Melange.Simulation;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// Reads what ngspice writes to its log. It names a netlist line by its number, or by its text with the names of parts written
/// out (<c>r.x1.r1</c>), and messages differ between versions. Checked with ngspice 42 and 47.
/// </summary>
public static partial class NgspiceLog
{
    /// <summary>The level of one line.</summary>
    public static LogLevel LevelOf(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return NodeValue().IsMatch(line) || CodeBlockUnloaded().IsMatch(line) ? LogLevel.Info : ErrorLine().IsMatch(line) || CodeBlockFailure().IsMatch(line) || CodeBlockNotLoaded().IsMatch(line) ? LogLevel.Error : WarningLine().IsMatch(line) ? LogLevel.Warning : LogLevel.Info;
    }

    /// <summary>The errors and warnings of a run, each once, on the objects that caused them.</summary>
    /// <param name="logText">The log.</param>
    /// <param name="netlistFileName">The netlist's file name, for locations.</param>
    /// <param name="sourceMap">What produced the netlist's lines and names.</param>
    /// <param name="succeeded">Whether the run gave results: then the attempts at finding an operating point that failed do not matter.</param>
    /// <param name="code">The code blocks of the run.</param>
    public static IReadOnlyList<Diagnostic> Diagnostics(string logText, string netlistFileName, SourceMap sourceMap, bool succeeded, IReadOnlyList<CodeBlockUse>? code = null)
    {
        ArgumentNullException.ThrowIfNull(logText);
        ArgumentNullException.ThrowIfNull(sourceMap);
        var lines = logText.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var found = new List<Diagnostic>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (CodeBlockFailure().Match(lines[i]) is { Success: true } failure)
            {
                var use = code?.FirstOrDefault(u => u.Designator == failure.Groups["name"].Value);
                var problem = Diagnostic.Error(NgspiceCodes.CodeBlockFailed, $"The code block {failure.Groups["name"].Value}{(use is null ? "" : $" ({use.Block.File})")} {failure.Groups["what"].Value}, so the run ended.");
                found.Add(use is null ? problem : problem.For(use.Part));
            }
            else if (CodeBlockNotLoaded().Match(lines[i]) is { Success: true } notLoaded)
            {
                // It goes on without the block and says nothing else.
                var use = code?.FirstOrDefault(u => lines[i].Contains(u.FileName, StringComparison.OrdinalIgnoreCase));
                var problem = Diagnostic.Error(NgspiceCodes.CodeBlockFailed, $"ngspice could not load the code block{(use is null ? "s of the circuit" : $" {use.Designator} ({use.Block.File})")}.");
                found.Add(use is null ? problem : problem.For(use.Part));
            }
            else if (Block().Match(lines[i]) is { Success: true } block)
            {
                // The line as ngspice reads it, then what is wrong with it.
                var message = lines.Skip(i + 1).TakeWhile(l => !EndOfBlock().IsMatch(l)).ToList();
                i += message.Count;
                var number = LineNumber(block);
                Add(Diagnostic.Error, message.Exists(l => MissingCodeModel().IsMatch(l)) ? MissingCodeModels : Sentence(message.Count > 1 ? message.Skip(1) : message), number, message.FirstOrDefault());
            }
            else if (NetlistLine().Match(lines[i]) is { Success: true } netlistLine)
            {
                if (i + 1 < lines.Count && !NetlistLine().IsMatch(lines[i + 1]))
                {
                    i++;

                    // It follows from the error before it.
                    if (!lines[i].StartsWith("Cannot compute substitute", StringComparison.OrdinalIgnoreCase) || found.Count == 0)
                    {
                        Add(Diagnostic.Error, lines[i], LineNumber(netlistLine), null);
                    }
                }
            }
            else if (UnknownSubcircuit().Match(lines[i]) is { Success: true } unknown)
            {
                Add(Diagnostic.Error, $"there is no subcircuit {unknown.Groups["text"].Value.Split(' ')[^1]}", null, unknown.Groups["text"].Value);
            }
            else if (SingularMatrix().Match(lines[i]) is { Success: true } singular)
            {
                if (!succeeded)
                {
                    AddSingular(singular.Groups["node"].Value);
                }
            }
            else if (MemoryNeeded().Match(lines[i]) is { Success: true } memory)
            {
                // Only on Windows, before the run. The lines after it say how it got there.
                Add(Diagnostic.Error, $"the results need {memory.Groups["size"].Value} of memory, more than there is. Use a larger time step or a shorter time, or save fewer signals.", null, null);
            }
            else if (NoStateToStart().IsMatch(lines[i]) && !succeeded)
            {
                Add(Diagnostic.Error, NoState, null, null);
            }
            else if (lines[i].StartsWith("doAnalyses:", StringComparison.OrdinalIgnoreCase))
            {
                Add(Diagnostic.Error, lines[i]["doAnalyses:".Length..].Trim(), null, null);
            }
            else if (LevelOf(lines[i]) == LogLevel.Warning && !Harmless().IsMatch(lines[i]))
            {
                Add(Diagnostic.Warning, WarningStart().Replace(lines[i], ""), null, null);
            }
            else if (LevelOf(lines[i]) == LogLevel.Error && !Consequence().IsMatch(lines[i]))
            {
                Add(Diagnostic.Error, lines[i], null, null);
            }
        }

        return found;

        void AddSingular(string node)
        {
            const string What = "found no solution. Is there a path to ground, or are voltage sources or inductors in parallel?";
            if (node.EndsWith("#branch", StringComparison.OrdinalIgnoreCase))
            {
                Add(Diagnostic.Error, What, null, node[..^"#branch".Length]);
                return;
            }

            var name = sourceMap.NodeOf(node.Replace('.', SourceMap.PathSeparator))?.DisplayName ?? node;
            Add(Diagnostic.Error, $"{What} Check the net {name}.", null, null);
        }

        void Add(Func<string, string, Diagnostic> create, string message, int? line, string? text)
        {
            var element = text is null ? null : ElementOf(text, sourceMap);
            var part = element?.Component ?? (line is { } n ? sourceMap.OriginOfLine(n)?.Object : null);
            var diagnostic = create(NgspiceCodes.SimulatorMessage, $"ngspice: {message}{(element is null ? "" : $" ({element.DisplayName})")}");
            if (found.Exists(d => d.Message == diagnostic.Message))
            {
                return;
            }

            diagnostic = line is { } number ? diagnostic.At(new SourceLocation(netlistFileName, number, 1)) : diagnostic;
            found.Add(part is { } id ? diagnostic.For(id) : diagnostic);
        }
    }

    /// <summary>The part a line is about: <c>r.x1.r1 in 0 1k</c> is R1 in X1, and what Melange added for a part is about that part.</summary>
    private static ElementInfo? ElementOf(string text, SourceMap sourceMap)
    {
        var path = text.Split([' ', '\t'], 2)[0].Split('.');
        if (path.Length > 2 && path[0].Length == 1)
        {
            path = path[1..];
        }

        path[^1] = Added().Replace(path[^1], "");
        return sourceMap.ElementOf(string.Join(SourceMap.PathSeparator, path));
    }

    private const string MissingCodeModels = "this installation lacks the code models that function blocks and logic parts need, which are in its files analog.cm and digital.cm. Install all of ngspice, or choose another installation in the settings.";

    private const string NoState = "the logic parts have no state to start from, as in an oscillator. If the loop has a capacitor, give its net a voltage with an .ic directive; if not, put a gate in it that holds it until the circuit has started.";

    private static int? LineNumber(Match match) =>
        int.TryParse(match.Groups["line"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    // What melange_host.h writes.
    [GeneratedRegex(@"^melange: code block (?<name>\S+) (?<what>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeBlockFailure();

    [GeneratedRegex(@"failed to load simulation binary|no entry function in \S*melange_code", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeBlockNotLoaded();

    // ngspice 47 says so on Windows after every run with a code block, and that the operation was successful.
    [GeneratedRegex(@"^error unloading co-simulation", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeBlockUnloaded();

    private static string Sentence(IEnumerable<string> lines) => string.Join("; ", lines);

    [GeneratedRegex(@"^(fatal\b|error\b|doAnalyses:|Netlist line no\.|could not find a valid modelname|.*\bsimulation\(s\) aborted|.*\binterrupted due to error)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    // A row of the operating point that ngspice prints, where a net may be named "error": "error      0.5".
    [GeneratedRegex(@"^\s*[^\s:]+\s+[-+]?(\d+(\.\d*)?(e[-+]?\d+)?|nan|inf)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NodeValue();

    [GeneratedRegex(@"^warning\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WarningLine();

    [GeneratedRegex(@"^warning\s*[:,]\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WarningStart();

    // "Error on line 3 or its substitute:", or "Error on line:" for a line of a block in ngspice 42.
    [GeneratedRegex(@"^Error on line\s*(?<line>\d+)?.*:$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Block();

    [GeneratedRegex(@"^(Simulation interrupted|Error\b|Warning\b|Note:)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndOfBlock();

    // ngspice 47 counts lines of its own too, but its "internal" number is the one of the file.
    [GeneratedRegex(@"^(Netlist line no\. (?<line>\d+)|Error in netlist line no\. \d+, new internal line no\. (?<line>\d+)):$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetlistLine();

    // What the .model line of a function block or a logic part gets when analog.cm or digital.cm was not loaded.
    [GeneratedRegex(@"unable to find definition of model melange_(fb|lg[a-z]*)_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MissingCodeModel();

    [GeneratedRegex(@"^Error: unknown subckt: (?<text>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnknownSubcircuit();

    [GeneratedRegex(@"^Warning: singular matrix:\s*check node (?<node>\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SingularMatrix();

    [GeneratedRegex(@"^Error: memory required \((?<size>[^)]+)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MemoryNeeded();

    // Logic parts that keep changing each other, alone or by way of a voltage.
    [GeneratedRegex(@"^Warning: Too many (iteration passes in event-driven circuits|analog/event-driven solution alternations)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoStateToStart();

    // Steps on the way to an operating point, and what every waveform without a DC value gives. A model that cannot be found is an error of its own.
    [GeneratedRegex(@"stepping failed|no DC value|can't find model|has no value, DC 0 assumed", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Harmless();

    [GeneratedRegex(@"^(fatal error|error: fatal error in ngspice)|simulation\(s\) aborted|interrupted due to error|^error - no node data", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Consequence();

    [GeneratedRegex(@"\A[avrlceg]melange_[a-z0-9]+_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Added();
}
