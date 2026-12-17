namespace Melange.Core.Units;

/// <summary>How a parser reads the scale factor <c>M</c>.</summary>
public enum ScaleRules
{
    /// <summary>
    /// Melange's own notation, for values people type: <c>M</c> and <c>Meg</c> are mega
    /// (1e6) and <c>m</c> is milli (1e-3).
    /// </summary>
    Melange,

    /// <summary>
    /// SPICE's notation, for values read from simulator files such as LTspice schematics,
    /// symbols and netlists: scale factors ignore case, so <c>M</c> is milli and only
    /// <c>Meg</c> is mega.
    /// </summary>
    Spice,
}
