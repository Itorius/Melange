namespace Melange.Core.Units;

/// <summary>A physical unit, used to label values for display.</summary>
public sealed class Unit
{
    private Unit(string name, string symbol)
    {
        Name = name;
        Symbol = symbol;
    }

    public static Unit Ohm { get; } = new("ohm", "Ω");

    public static Unit Farad { get; } = new("farad", "F");

    public static Unit Henry { get; } = new("henry", "H");

    public static Unit Volt { get; } = new("volt", "V");

    public static Unit Ampere { get; } = new("ampere", "A");

    public static Unit Second { get; } = new("second", "s");

    public static Unit Hertz { get; } = new("hertz", "Hz");

    public string Name { get; }

    public string Symbol { get; }

    public override string ToString() => Symbol;
}
