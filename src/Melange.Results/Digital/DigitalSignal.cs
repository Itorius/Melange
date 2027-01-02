namespace Melange.Results.Digital;

/// <summary>A net that the simulator kept as a digital signal.</summary>
public sealed class DigitalSignal
{
    /// <param name="net">The net, as in the names of the other vectors: <c>x1:clk</c>.</param>
    /// <param name="highLevel">The voltage of a high level, which is the supply of the part that drives the net. A low one is 0 V.</param>
    /// <param name="runs">Its course in each run, in their order.</param>
    public DigitalSignal(string net, double highLevel, IReadOnlyList<LogicWave> runs)
    {
        Net = net;
        HighLevel = highLevel;
        Runs = runs;
    }

    /// <summary><c>D(clk)</c>.</summary>
    public string Name => $"D({Net})";

    public string Net { get; }

    public double HighLevel { get; }

    public IReadOnlyList<LogicWave> Runs { get; }

    public override string ToString() => Name;
}
