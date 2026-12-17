using System.Text;

namespace Melange.Netlist;

/// <summary>Builds netlist text line by line, recording what produced each line for the source map.</summary>
public sealed class NetlistTextBuilder
{
    private readonly StringBuilder _text = new();
    private readonly List<Origin?> _origins = [];

    public int LineCount => _origins.Count;

    /// <summary>Adds one or more lines (split on line breaks), all attributed to <paramref name="origin"/>.</summary>
    public void Line(string text, Origin? origin = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            _text.Append(line).Append('\n');
            _origins.Add(origin);
        }
    }

    public string Text => _text.ToString();

    public IReadOnlyList<Origin?> Origins => _origins;
}
