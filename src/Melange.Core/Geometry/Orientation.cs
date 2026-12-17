namespace Melange.Core.Geometry;

/// <summary>
/// One of the eight orientations of a symbol: a rotation by a multiple of 90 degrees,
/// optionally followed by a horizontal mirror. The names follow LTspice: <c>R0</c>, <c>R90</c>,
/// <c>R180</c>, <c>R270</c>, and <c>M0</c> to <c>M270</c> for the mirrored ones.
/// </summary>
/// <remarks>
/// With the y axis pointing down, <c>R90</c> maps (x, y) to (-y, x), a quarter turn clockwise
/// on screen. A mirror maps (x, y) to (-x, y) and is applied after the rotation, as in LTspice:
/// <c>M90</c> maps (x, y) to (y, x) and <c>M270</c> maps it to (-y, -x).
/// <c>default(Orientation)</c> is <c>R0</c>. Orientations form a group: <see cref="Then"/> composes them and <see cref="Inverse"/> undoes one.
/// </remarks>
public readonly record struct Orientation
{
    private Orientation(int quarterTurns, bool mirrored)
    {
        QuarterTurns = quarterTurns;
        Mirrored = mirrored;
    }

    public static Orientation R0 => new(0, false);

    public static Orientation R90 => new(1, false);

    public static Orientation R180 => new(2, false);

    public static Orientation R270 => new(3, false);

    public static Orientation M0 => new(0, true);

    public static Orientation M90 => new(1, true);

    public static Orientation M180 => new(2, true);

    public static Orientation M270 => new(3, true);

    public static IReadOnlyList<Orientation> All { get; } = [R0, R90, R180, R270, M0, M90, M180, M270];

    /// <summary>Number of clockwise quarter turns, 0 to 3.</summary>
    public int QuarterTurns { get; }

    /// <summary>Whether x is negated after rotating.</summary>
    public bool Mirrored { get; }

    public int Degrees => QuarterTurns * 90;

    public static Orientation Create(int quarterTurns, bool mirrored) => new(((quarterTurns % 4) + 4) % 4, mirrored);

    public GridPoint Apply(GridPoint p)
    {
        var rotated = QuarterTurns switch
        {
            0 => p,
            1 => new GridPoint(-p.Y, p.X),
            2 => new GridPoint(-p.X, -p.Y),
            _ => new GridPoint(p.Y, -p.X),
        };
        return Mirrored ? rotated with { X = -rotated.X } : rotated;
    }

    /// <summary>The orientation that applies this one first and then <paramref name="next"/>.</summary>
    public Orientation Then(Orientation next)
    {
        // next(this(p)) = M^n R(b) M^t R(a) p, and R(b) M = M R(-b), so the result is
        // R(a ± b) followed by the combined mirror.
        var turns = Mirrored ? QuarterTurns - next.QuarterTurns : QuarterTurns + next.QuarterTurns;
        return Create(turns, Mirrored != next.Mirrored);
    }

    /// <summary>The orientation that undoes this one. Mirrored orientations are their own inverse.</summary>
    public Orientation Inverse() => Mirrored ? this : Create(-QuarterTurns, false);

    public override string ToString() => $"{(Mirrored ? 'M' : 'R')}{Degrees}";

    public static bool TryParse(string? text, out Orientation orientation)
    {
        orientation = default;
        if (text is null || text.Length < 2)
        {
            return false;
        }

        var mirrored = text[0] switch
        {
            'R' or 'r' => false,
            'M' or 'm' => true,
            _ => (bool?)null,
        };
        if (mirrored is null)
        {
            return false;
        }

        var turns = text.AsSpan(1) switch
        {
            "0" => 0,
            "90" => 1,
            "180" => 2,
            "270" => 3,
            _ => -1,
        };
        if (turns < 0)
        {
            return false;
        }

        orientation = new Orientation(turns, mirrored.Value);
        return true;
    }

    public static Orientation Parse(string text) =>
        TryParse(text, out var orientation)
            ? orientation
            : throw new FormatException($"'{text}' is not an orientation; expected R0, R90, R180, R270, M0, M90, M180 or M270.");
}
