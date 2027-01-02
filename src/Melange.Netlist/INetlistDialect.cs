using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Library.VerilogA;

namespace Melange.Netlist;

/// <summary>Options for writing one netlist.</summary>
public sealed record NetlistWriteOptions;

/// <summary>A part whose model is written in Verilog-A, which a run has to load.</summary>
/// <param name="Model">The model.</param>
/// <param name="Part">The part.</param>
/// <param name="Designator">What the part is called on the sheet.</param>
/// <param name="Pins">How many pins the netlist gives the model.</param>
public sealed record VerilogAUse(VerilogAModel Model, ObjectId Part, string Designator, int Pins);

/// <summary>A written netlist: its text, file extension, source map with line numbers, and problems found.</summary>
public sealed record NetlistArtifact(string Text, string FileExtension, SourceMap SourceMap, IReadOnlyList<Diagnostic> Diagnostics)
{
    /// <summary>The values of the parts in each tolerance run; null when the profile has none.</summary>
    public ToleranceRuns? Tolerance { get; init; }

    /// <summary>The parts with models in Verilog-A.</summary>
    public IReadOnlyList<VerilogAUse> VerilogA { get; init; } = [];

    /// <summary>The code blocks.</summary>
    public IReadOnlyCollection<CodeBlockUse> CodeBlocks { get; init; } = [];

    public bool HasErrors => Diagnostics.Any(d => d.IsError);
}

/// <summary>
/// Prints the neutral IR in one simulator's syntax (docs/architecture/04-netlisting.md, "Dialects").
/// Each simulator package provides one.
/// </summary>
public interface INetlistDialect
{
    /// <summary>The dialect id, also used to pick per-dialect component templates (<c>ltspice</c>).</summary>
    string Id { get; }

    /// <summary>
    /// Whether the simulator takes a net's name as it is, on element lines as in expressions. Other names are changed
    /// (<see cref="SpiceNames.Sanitize"/>), and then expressions and directives that use them no longer match.
    /// </summary>
    bool IsNodeName(string name) => SpiceNames.IsPlain(name);

    /// <summary>
    /// Problems with expressing the document in this dialect. Only dialect-specific ones: what
    /// elaboration already reported is not repeated.
    /// </summary>
    IEnumerable<Diagnostic> Validate(NetlistDocument document);

    /// <summary>Whether <see cref="CheckParts"/> can find anything; making its document takes time.</summary>
    bool ChecksParts => false;

    /// <summary>The parts of the document that the simulator cannot run, whatever the profile. <see cref="Write"/> reports them too.</summary>
    IEnumerable<Diagnostic> CheckParts(NetlistDocument document) => [];

    /// <summary>
    /// Writes the netlist. The artifact's diagnostics include <see cref="Validate"/>'s, so there is
    /// no need to call both. When it has errors, the text is for inspection only: do not simulate it.
    /// </summary>
    NetlistArtifact Write(NetlistDocument document, NetlistWriteOptions? options = null);

    /// <summary>
    /// The statements that carry the profile of <paramref name="document"/>, as directives for a schematic of the simulator: its
    /// analysis, sweeps, measurements, options and saved vectors, in netlist names. Without tolerance runs, which change
    /// the parts too.
    /// </summary>
    IReadOnlyList<string> ProfileLines(NetlistDocument document) => [];
}
