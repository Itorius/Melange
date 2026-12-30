using System.Collections.Frozen;

namespace Melange.Simulators.Ngspice;

/// <summary>The names <c>.options</c> can set in ngspice, which ignores others without a word.</summary>
internal static class NgspiceOptions
{
    public const string Tolerance = "reltol";

    /// <summary>For circuits with LTspice's models, see <see cref="NgspiceModels.HasLibraryModels"/>.</summary>
    public const string LibraryTolerance = "1e-5";

    private static readonly FrozenSet<string> Known = new[]
    {
        "abstol", "absdv", "acct", "autostop", "badmos3", "bypass", "chgtol", "convabsstep", "convlimit", "convstep", "copynodesets", "cshunt",
        "defad", "defas", "defl", "defm", "defw", "epsmin", "gmin", "gminfactor", "gminsteps", "gshunt", "indverbosity", "interp", "itl1", "itl2",
        "itl3", "itl4", "itl5", "itl6", "keepopinfo", "klu", "klu_memgrow_factor", "list", "lteabstol", "ltereltol", "ltetrtol", "maxevtiter",
        "maxopalter", "maxord", "maxwarns", "method", "minbreak", "newtrunc", "node", "nodedamping", "noacct", "noinit", "nomod", "noopac",
        "noopalter", "noopiter", "nopage", "norefvalue", "num_threads", "oldlimit", "opts", "pivrel", "pivtol", "ramptime", "reldv", "reltol",
        "rseries", "rshunt", "savecurrents", "scale", "seed", "seedinfo", "sparse", "srcsteps", "temp", "tnom", "trtol", "trytocompact", "vntol", "warn",
        "xmu", "xtrtol",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsKnown(string name) => Known.Contains(name);

    /// <summary>LTspice's waveform compression, which ngspice does not have: its results are always exact.</summary>
    public static bool IsDropped(string name) => name.Equals("plotwinsize", StringComparison.OrdinalIgnoreCase);

    public static string UnknownMessage(string name) => $"ngspice has no option {name}; it has no effect.";
}
