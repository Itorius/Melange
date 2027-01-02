using System.Globalization;
using System.Numerics;

namespace Melange.Results.Digital;

/// <summary>How the value of several digital signals together is written.</summary>
public enum BusFormat
{
    Hexadecimal,
    Decimal,
    Binary,
}

public static class BusFormats
{
    /// <summary>
    /// The value of a bus. In binary every signal has a digit, and in hexadecimal every four: <c>x</c> when one of them is unknown,
    /// <c>z</c> when nothing drives any. A decimal number has no such digits, so there the whole value is <c>x</c> or <c>z</c>.
    /// </summary>
    /// <param name="format">How to write it.</param>
    /// <param name="states">The signals, the most significant one first.</param>
    public static string Write(this BusFormat format, ReadOnlySpan<LogicState> states)
    {
        if (format == BusFormat.Decimal)
        {
            if (Undefined(states) is { } undefined)
            {
                return undefined.ToText();
            }

            var value = BigInteger.Zero;
            foreach (var state in states)
            {
                value = (value << 1) + (state == LogicState.High ? 1 : 0);
            }

            return value.ToString(CultureInfo.InvariantCulture);
        }

        var perDigit = format == BusFormat.Binary ? 1 : 4;
        var digits = new char[(states.Length + perDigit - 1) / perDigit];
        for (var d = digits.Length - 1; d >= 0; d--)
        {
            // Digits are counted from the right, so the first one may have fewer signals.
            var end = states.Length - ((digits.Length - 1 - d) * perDigit);
            var digit = states[Math.Max(0, end - perDigit)..end];
            if (Undefined(digit) is { } undefined)
            {
                digits[d] = undefined.ToText()[0];
                continue;
            }

            var value = 0;
            foreach (var state in digit)
            {
                value = (value << 1) + (state == LogicState.High ? 1 : 0);
            }

            digits[d] = "0123456789ABCDEF"[value];
        }

        return new string(digits);
    }

    /// <summary>What signals are together when they have no value: undriven when all are, else unknown; null when they have one.</summary>
    public static LogicState? Undefined(ReadOnlySpan<LogicState> states)
    {
        var undriven = states.Count(LogicState.HighImpedance);
        return undriven > 0 && undriven == states.Length ? LogicState.HighImpedance
            : undriven > 0 || states.Contains(LogicState.Unknown) ? LogicState.Unknown
            : null;
    }
}
