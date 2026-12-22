namespace Melange.Results.Expressions;

/// <summary>
/// The unit of a (sub)expression as powers of volt, ampere and the square root of a second, so that <c>V(a)*I(R1)</c> is in W and
/// <c>V(a)/I(R1)</c> in Ω. Half seconds are for noise densities (V/√Hz). A plain number adapts to what it is added to (<c>V(a)+1</c> is in V).
/// </summary>
internal readonly record struct ExpressionUnit
{
    private ExpressionUnit(int volt, int ampere, int halfSeconds, string? special = null, bool isUnknown = false, bool isNumber = false)
    {
        Volt = volt;
        Ampere = ampere;
        HalfSeconds = halfSeconds;
        Special = special;
        IsUnknown = isUnknown;
        IsNumber = isNumber;
    }

    public static ExpressionUnit Number { get; } = new(0, 0, 0, isNumber: true);

    public static ExpressionUnit None { get; } = new(0, 0, 0);

    public static ExpressionUnit Unknown { get; } = new(0, 0, 0, isUnknown: true);

    public static ExpressionUnit Decibel { get; } = new(0, 0, 0, "dB");

    public static ExpressionUnit Degree { get; } = new(0, 0, 0, "°");

    private int Volt { get; }

    private int Ampere { get; }

    private int HalfSeconds { get; }

    private string? Special { get; }

    private bool IsUnknown { get; }

    private bool IsNumber { get; }

    private bool IsPlain => Special is null && !IsUnknown;

    /// <summary>The symbol, or empty when there is none or no common one.</summary>
    public string Symbol => Special ?? (IsUnknown ? "" : (Volt, Ampere, HalfSeconds) switch
    {
        (1, 0, 0) => "V",
        (0, 1, 0) => "A",
        (0, 0, 2) => "s",
        (0, 0, -2) => "Hz",
        (1, 1, 0) => "W",
        (1, 1, 2) => "J",
        (1, -1, 0) => "Ω",
        (-1, 1, 0) => "S",
        (0, 1, 2) => "C",
        (1, 0, 2) => "Wb",
        (1, 0, -2) => "V/s",
        (0, 1, -2) => "A/s",
        (2, 0, 0) => "V²",
        (0, 2, 0) => "A²",
        (1, 0, 1) => "V/√Hz",
        (0, 1, 1) => "A/√Hz",
        (2, 0, 2) => "V²/Hz",
        (0, 2, 2) => "A²/Hz",
        _ => "",
    });

    public static ExpressionUnit Of(ResultVector vector) => vector.Kind switch
    {
        VectorKind.Voltage => new(1, 0, 0),
        VectorKind.Current => new(0, 1, 0),
        VectorKind.Time => new(0, 0, 2),
        VectorKind.Frequency => new(0, 0, -2),
        _ => vector.Unit switch
        {
            "V/√Hz" => new(1, 0, 1),
            "A/√Hz" => new(0, 1, 1),
            _ => Unknown,
        },
    };

    public static ExpressionUnit Sum(ExpressionUnit a, ExpressionUnit b) =>
        a.IsNumber ? b : b.IsNumber || a == b ? a : Unknown;

    public static ExpressionUnit Product(ExpressionUnit a, ExpressionUnit b) =>
        a.IsNumber ? b : b.IsNumber ? a : a.IsPlain && b.IsPlain ? new(a.Volt + b.Volt, a.Ampere + b.Ampere, a.HalfSeconds + b.HalfSeconds) : Unknown;

    public static ExpressionUnit Quotient(ExpressionUnit a, ExpressionUnit b) =>
        b.IsNumber ? a : a.IsPlain && b.IsPlain ? new(a.Volt - b.Volt, a.Ampere - b.Ampere, a.HalfSeconds - b.HalfSeconds) : Unknown;

    public ExpressionUnit Power(double? exponent)
    {
        if (IsNumber || !IsPlain)
        {
            return IsNumber ? this : Unknown;
        }

        return exponent is { } p && p == Math.Round(p) && Math.Abs(p) <= 8
            ? new(Volt * (int)p, Ampere * (int)p, HalfSeconds * (int)p)
            : exponent == 0.5 ? Root() : this == None ? None : Unknown;
    }

    public ExpressionUnit Root() =>
        IsNumber ? this : IsPlain && Volt % 2 == 0 && Ampere % 2 == 0 && HalfSeconds % 2 == 0 ? new(Volt / 2, Ampere / 2, HalfSeconds / 2) : Unknown;
}
