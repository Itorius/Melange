namespace Melange.Results.Digital;

/// <summary>What a digital signal can be.</summary>
public enum LogicState : byte
{
    Low,
    High,

    /// <summary>Either of the two, such as a flip-flop that was never set.</summary>
    Unknown,

    /// <summary>Nothing drives the net.</summary>
    HighImpedance,
}

public static class LogicStates
{
    /// <summary>0 or 1; NaN, which is no value, for a state that is neither.</summary>
    public static double ToNumber(this LogicState state) => state switch
    {
        LogicState.Low => 0,
        LogicState.High => 1,
        _ => double.NaN,
    };

    /// <summary>The state as <c>0</c>, <c>1</c>, <c>x</c> or <c>z</c>, as in VCD files and Verilog.</summary>
    public static string ToText(this LogicState state) => state switch
    {
        LogicState.Low => "0",
        LogicState.High => "1",
        LogicState.Unknown => "x",
        _ => "z",
    };
}
