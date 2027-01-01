using Melange.Analysis;

namespace Melange.Netlist;

/// <summary>
/// Finds what a profile refers to in a netlist: names in the user's words or in the netlist's, and vectors such as
/// <c>V(out)</c>. Paths into blocks have a <see cref="SourceMap.PathSeparator"/>, as in LTspice's results.
/// </summary>
public static class NetlistNames
{
    /// <summary>The element a user name refers to: its netlist name or its designator.</summary>
    public static NetlistElement? FindElement(NetlistDocument document, string name) =>
        document.Elements.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? document.Elements.FirstOrDefault(e => string.Equals(e.Designator, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>An element inside a block, by its path in netlist names or in the user's (<c>X1:R1</c>).</summary>
    public static ElementInfo? FindInBlock(NetlistDocument document, string path) =>
        document.SourceMap.ElementOf(path)
        ?? document.SourceMap.Elements.Values.FirstOrDefault(e => string.Equals(e.DisplayName, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>A node by its netlist name or the user's net name.</summary>
    public static string? FindNode(NetlistDocument document, string name) =>
        document.SourceMap.NodeOf(name)?.Node
        ?? document.SourceMap.Nodes.Values.FirstOrDefault(n => string.Equals(n.DisplayName, name, StringComparison.OrdinalIgnoreCase))?.Node;

    /// <summary>
    /// Rewrites <c>V(net)</c>, <c>V(a,b)</c>, <c>D(net)</c> and <c>I(element)</c> with netlist names; null when a
    /// name is unknown. Other forms (wildcards, device currents such as <c>Ib(Q1)</c>) pass through.
    /// </summary>
    public static string? MapVector(NetlistDocument document, string vector)
    {
        var open = vector.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !vector.EndsWith(')') || vector.Contains('*', StringComparison.Ordinal) || vector.Contains('?', StringComparison.Ordinal))
        {
            return vector;
        }

        var kind = vector[..open];
        var arguments = vector[(open + 1)..^1].Split(',');
        if (kind.Equals("V", StringComparison.OrdinalIgnoreCase))
        {
            var nodes = arguments.Select(a => FindNode(document, a.Trim())).ToList();
            return nodes.Any(n => n is null) ? null : $"V({string.Join(',', nodes)})";
        }

        // A digital signal; what has no net between the parentheses is a derivative.
        if (DigitalNode(document, vector) is { } digital)
        {
            return $"D({digital})";
        }

        if (kind.Equals("I", StringComparison.OrdinalIgnoreCase) && arguments.Length == 1)
        {
            var name = arguments[0].Trim();
            return FindElement(document, name)?.Name is { } element ? $"I({element})"
                : FindInBlock(document, name) is { } inside ? $"I({inside.Element})"
                : null;
        }

        return vector;
    }

    /// <summary>The node that <c>D(clk)</c> is the digital signal of; null for anything else.</summary>
    public static string? DigitalNode(NetlistDocument document, string vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        return vector.StartsWith("D(", StringComparison.OrdinalIgnoreCase) && vector.EndsWith(')') ? FindNode(document, vector[2..^1].Trim()) : null;
    }

    /// <summary>Why the output of a transfer function is not in the circuit; null when it is, or when its form is wrong, which the profile reports.</summary>
    public static string? TransferFunctionProblem(NetlistDocument document, TransferFunction tf) =>
        tf.OutputSource is { } source
            ? FindElement(document, source) is { } element && element.Definition.SpicePrefix.Equals("V", StringComparison.OrdinalIgnoreCase) ? null
                : $"The output {tf.Output} of the transfer function is not the current of a voltage source at the top level of this circuit."
            : Noise.Nets(tf.Output) is not null && MapVector(document, tf.Output) is null ? $"The output {tf.Output} of the transfer function does not name a net of this circuit."
            : null;

    /// <summary>
    /// A vector of the profile's results in netlist names. Noise results have the names of parts where others have those of
    /// nets: <c>V(R1)</c> is what R1 adds to the output noise.
    /// </summary>
    public static string? MapResult(NetlistDocument document, string vector)
    {
        if (document.Profile.Analysis is not Noise || !vector.StartsWith("V(", StringComparison.OrdinalIgnoreCase) || !vector.EndsWith(')'))
        {
            return MapVector(document, vector);
        }

        var name = vector[2..^1].Trim();
        return name.ToLowerInvariant() is "onoise" or "inoise" ? vector
            : (FindElement(document, name)?.Name ?? FindInBlock(document, name)?.Element) is { } element ? $"V({element})"
            : null;
    }
}
