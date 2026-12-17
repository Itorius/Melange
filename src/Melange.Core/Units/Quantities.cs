using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Melange.Core.Diagnostics;

namespace Melange.Core.Units;

/// <summary>A typed physical quantity whose <see cref="Value"/> is in the unit's base unit.</summary>
public interface IQuantity<TSelf> : IEquatable<TSelf>, IComparable<TSelf>
    where TSelf : struct, IQuantity<TSelf>
{
    static abstract Unit Unit { get; }

    double Value { get; }

    static abstract TSelf FromValue(double value);
}

/// <summary>Parsing and formatting shared by all quantities.</summary>
public static class Quantity
{
    /// <summary>Parses a number such as <c>4k7</c> or <c>10uF</c>; expressions are rejected.</summary>
    public static bool TryParse<T>(string? text, [NotNullWhen(true)] out T? quantity, out Diagnostic? diagnostic)
        where T : struct, IQuantity<T>
    {
        quantity = null;
        if (!EngineeringNotation.TryParseNumber(text, out var number, out diagnostic))
        {
            return false;
        }

        quantity = T.FromValue(number);
        return true;
    }

    /// <summary>The value as it goes into a netlist, for example <c>4.7k</c>.</summary>
    public static string ToSpiceString<T>(this T quantity)
        where T : struct, IQuantity<T> => EngineeringNotation.FormatSpice(quantity.Value);

    /// <summary>The value for people, for example <c>4.7 kΩ</c>.</summary>
    public static string ToDisplayString<T>(this T quantity, int? significantDigits = null)
        where T : struct, IQuantity<T> => EngineeringNotation.FormatDisplay(quantity.Value, T.Unit, significantDigits);
}

/// <summary>An electrical resistance, in ohms.</summary>
public readonly record struct Resistance(double Value) : IQuantity<Resistance>, IComparisonOperators<Resistance, Resistance, bool>
{
    public static Unit Unit => Unit.Ohm;

    public static Resistance FromValue(double value) => new(value);

    public int CompareTo(Resistance other) => Value.CompareTo(other.Value);

    public static bool operator <(Resistance left, Resistance right) => left.Value < right.Value;

    public static bool operator >(Resistance left, Resistance right) => left.Value > right.Value;

    public static bool operator <=(Resistance left, Resistance right) => left.Value <= right.Value;

    public static bool operator >=(Resistance left, Resistance right) => left.Value >= right.Value;

    public override string ToString() => this.ToDisplayString();
}

/// <summary>A capacitance, in farads.</summary>
public readonly record struct Capacitance(double Value) : IQuantity<Capacitance>, IComparisonOperators<Capacitance, Capacitance, bool>
{
    public static Unit Unit => Unit.Farad;

    public static Capacitance FromValue(double value) => new(value);

    public int CompareTo(Capacitance other) => Value.CompareTo(other.Value);

    public static bool operator <(Capacitance left, Capacitance right) => left.Value < right.Value;

    public static bool operator >(Capacitance left, Capacitance right) => left.Value > right.Value;

    public static bool operator <=(Capacitance left, Capacitance right) => left.Value <= right.Value;

    public static bool operator >=(Capacitance left, Capacitance right) => left.Value >= right.Value;

    public override string ToString() => this.ToDisplayString();
}

/// <summary>An inductance, in henries.</summary>
public readonly record struct Inductance(double Value) : IQuantity<Inductance>, IComparisonOperators<Inductance, Inductance, bool>
{
    public static Unit Unit => Unit.Henry;

    public static Inductance FromValue(double value) => new(value);

    public int CompareTo(Inductance other) => Value.CompareTo(other.Value);

    public static bool operator <(Inductance left, Inductance right) => left.Value < right.Value;

    public static bool operator >(Inductance left, Inductance right) => left.Value > right.Value;

    public static bool operator <=(Inductance left, Inductance right) => left.Value <= right.Value;

    public static bool operator >=(Inductance left, Inductance right) => left.Value >= right.Value;

    public override string ToString() => this.ToDisplayString();
}

/// <summary>A voltage, in volts.</summary>
public readonly record struct Voltage(double Value) : IQuantity<Voltage>, IComparisonOperators<Voltage, Voltage, bool>
{
    public static Unit Unit => Unit.Volt;

    public static Voltage FromValue(double value) => new(value);

    public int CompareTo(Voltage other) => Value.CompareTo(other.Value);

    public static bool operator <(Voltage left, Voltage right) => left.Value < right.Value;

    public static bool operator >(Voltage left, Voltage right) => left.Value > right.Value;

    public static bool operator <=(Voltage left, Voltage right) => left.Value <= right.Value;

    public static bool operator >=(Voltage left, Voltage right) => left.Value >= right.Value;

    public override string ToString() => this.ToDisplayString();
}

/// <summary>A current, in amperes.</summary>
public readonly record struct Current(double Value) : IQuantity<Current>, IComparisonOperators<Current, Current, bool>
{
    public static Unit Unit => Unit.Ampere;

    public static Current FromValue(double value) => new(value);

    public int CompareTo(Current other) => Value.CompareTo(other.Value);

    public static bool operator <(Current left, Current right) => left.Value < right.Value;

    public static bool operator >(Current left, Current right) => left.Value > right.Value;

    public static bool operator <=(Current left, Current right) => left.Value <= right.Value;

    public static bool operator >=(Current left, Current right) => left.Value >= right.Value;

    public override string ToString() => this.ToDisplayString();
}

/// <summary>A time, in seconds.</summary>
public readonly record struct Time(double Value) : IQuantity<Time>, IComparisonOperators<Time, Time, bool>
{
    public static Unit Unit => Unit.Second;

    public static Time FromValue(double value) => new(value);

    public int CompareTo(Time other) => Value.CompareTo(other.Value);

    public static bool operator <(Time left, Time right) => left.Value < right.Value;

    public static bool operator >(Time left, Time right) => left.Value > right.Value;

    public static bool operator <=(Time left, Time right) => left.Value <= right.Value;

    public static bool operator >=(Time left, Time right) => left.Value >= right.Value;

    public override string ToString() => this.ToDisplayString();
}

/// <summary>A frequency, in hertz.</summary>
public readonly record struct Frequency(double Value) : IQuantity<Frequency>, IComparisonOperators<Frequency, Frequency, bool>
{
    public static Unit Unit => Unit.Hertz;

    public static Frequency FromValue(double value) => new(value);

    public int CompareTo(Frequency other) => Value.CompareTo(other.Value);

    public static bool operator <(Frequency left, Frequency right) => left.Value < right.Value;

    public static bool operator >(Frequency left, Frequency right) => left.Value > right.Value;

    public static bool operator <=(Frequency left, Frequency right) => left.Value <= right.Value;

    public static bool operator >=(Frequency left, Frequency right) => left.Value >= right.Value;

    public override string ToString() => this.ToDisplayString();
}
