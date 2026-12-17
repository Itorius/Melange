using Melange.Core.Diagnostics;

namespace Melange.Netlist;

/// <summary>Options for writing one netlist.</summary>
public sealed record NetlistWriteOptions;

/// <summary>A written netlist: its text, file extension, source map with line numbers, and problems found.</summary>
public sealed record NetlistArtifact(string Text, string FileExtension, SourceMap SourceMap, IReadOnlyList<Diagnostic> Diagnostics)
{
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

    /// <summary>Problems that stop the document being written for this simulator.</summary>
    IEnumerable<Diagnostic> Validate(NetlistDocument document);

    NetlistArtifact Write(NetlistDocument document, NetlistWriteOptions? options = null);
}
