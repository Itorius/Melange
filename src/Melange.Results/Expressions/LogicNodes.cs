using Melange.Results.Digital;

namespace Melange.Results.Expressions;

/// <summary>The functions that make lanes, for what writes expressions for the user.</summary>
public static class LogicFunctions
{
    public const string Logic = "logic";
    public const string Hexadecimal = "hex";
    public const string Decimal = "dec";
    public const string Binary = "bin";

    /// <summary>The function that writes a bus in a format.</summary>
    public static string NameOf(BusFormat format) => format switch
    {
        BusFormat.Decimal => Decimal,
        BusFormat.Binary => Binary,
        _ => Hexadecimal,
    };
}

/// <summary>A voltage as a digital signal: 1 from the threshold on, else 0.</summary>
internal sealed class ThresholdNode(ExpressionNode operand, double threshold) : ExpressionNode(false, ExpressionUnit.None)
{
    /// <summary>A net that is digital already has its changes where they are, and not at the points of the plot.</summary>
    public override LogicLane Logic => field ??= new LogicLane(
        [operand is VectorNode { Vector.Storage: DigitalStorage digital } && threshold > 0 && threshold <= digital.High ? new DigitalSource(digital) : new ThresholdSource(operand.Read, threshold)], null);

    public override void Read(int start, Span<double> destination)
    {
        operand.Read(start, destination);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = double.IsNaN(destination[i]) ? double.NaN : destination[i] >= threshold ? 1 : 0;
        }
    }
}

/// <summary>Digital signals as the digits of a binary number. Without a value while one of them is unknown.</summary>
internal sealed class BusNode : ExpressionNode
{
    private readonly IReadOnlyList<ExpressionNode> _parts;

    public BusNode(IReadOnlyList<ExpressionNode> parts, BusFormat format)
        : base(false, ExpressionUnit.None)
    {
        _parts = parts;
        Logic = new LogicLane([.. parts.SelectMany(p => p.Logic!.Bits)], format);
    }

    public override LogicLane Logic { get; }

    public override void Read(int start, Span<double> destination)
    {
        using var part = new Rented<double>(destination.Length);
        destination.Clear();
        foreach (var node in _parts)
        {
            // A part can be a bus itself, with several digits.
            var weight = Math.Pow(2, node.Logic!.Bits.Count);
            node.Read(start, part.Span);
            for (var i = 0; i < destination.Length; i++)
            {
                destination[i] = (destination[i] * weight) + part.Span[i];
            }
        }
    }
}
