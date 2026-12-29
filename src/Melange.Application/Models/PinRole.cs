using System.Text.RegularExpressions;

namespace Melange.Application.Models;

/// <summary>What a pin of a vendor's subcircuit does, as far as its name tells.</summary>
internal enum PinRole
{
    Other,
    InPlus,
    InMinus,
    Input,
    Output,
    SupplyPlus,
    SupplyMinus,
    Ground,
    Drain,
    Gate,
    Source,
    Collector,
    Base,
    Emitter,
    Anode,
    Cathode,
}

/// <summary>Reads pin names: those in a <c>.subckt</c> line (<c>VCC</c>) and those in its comments (<c>positive power supply</c>).</summary>
internal static partial class PinRoles
{
    private static readonly (Regex Pattern, PinRole Role, string Name)[] Known =
    [
        (InPlus(), PinRole.InPlus, "IN+"),
        (InMinus(), PinRole.InMinus, "IN-"),
        (SupplyPlus(), PinRole.SupplyPlus, "V+"),
        (SupplyMinus(), PinRole.SupplyMinus, "V-"),
        (Ground(), PinRole.Ground, "GND"),
        (Output(), PinRole.Output, "OUT"),
        (Input(), PinRole.Input, "IN"),
        (Drain(), PinRole.Drain, "D"),
        (Gate(), PinRole.Gate, "G"),
        (Source(), PinRole.Source, "S"),
        (Collector(), PinRole.Collector, "C"),
        (Base(), PinRole.Base, "B"),
        (Emitter(), PinRole.Emitter, "E"),
        (Anode(), PinRole.Anode, "A"),
        (Cathode(), PinRole.Cathode, "K"),
    ];

    public static PinRole Of(string name) => Array.Find(Known, k => k.Pattern.IsMatch(name)).Role;

    /// <summary>The usual short name for what a comment calls a pin: <c>IN+</c> for <c>non-inverting input</c>; others are cut to fit a symbol.</summary>
    public static string ShortName(string label)
    {
        const int Longest = 16;
        if ((label.Length > 4 || label.ToUpperInvariant() is "GATE" or "BASE") && Array.Find(Known, k => k.Pattern.IsMatch(label)).Name is { } name)
        {
            return name;
        }

        return label.Length <= Longest ? label : label[..Longest].TrimEnd();
    }

    [GeneratedRegex(@"^(non[- ]?inv(erting)?([- ]in(put)?)?|positive input|\+ ?in(put)?|in(put)?[ _]?(\+|p|pos|plus)|vin\+|vinp|\+|ninv)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InPlus();

    [GeneratedRegex(@"^(inv(erting)?([- ]in(put)?)?|negative input|- ?in(put)?|in(put)?[ _]?(-|n|m|neg|minus)|vin-|vinn|-)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InMinus();

    [GeneratedRegex(@"^(positive ([- ]?power[- ]?)?supply|v\+|\+v|\+?vcc\+?|\+?vdd|\+?vs\+?|vpos|avdd|dvdd|vbat)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SupplyPlus();

    [GeneratedRegex(@"^(negative ([- ]?power[- ]?)?supply|v-|-v|vcc-|-vcc|-?vee|-?vss|-vs|vs-|vneg)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SupplyMinus();

    [GeneratedRegex(@"^(ground|[apd]?gnd|vgnd|com(mon)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ground();

    [GeneratedRegex(@"^(v?out(put)?[0-9ab]?|vo|sw)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Output();

    [GeneratedRegex(@"^(v?in(put)?[0-9ab]?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Input();

    [GeneratedRegex(@"^(d|drain)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Drain();

    [GeneratedRegex(@"^(g|gate)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Gate();

    [GeneratedRegex(@"^(s|source)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Source();

    [GeneratedRegex(@"^(c|collector)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Collector();

    [GeneratedRegex(@"^(b|base)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Base();

    [GeneratedRegex(@"^(e|emitter)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Emitter();

    [GeneratedRegex(@"^(a|anode)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Anode();

    [GeneratedRegex(@"^(k|cathode|kathode)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Cathode();
}
