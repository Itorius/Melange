namespace Melange.Controls.Schematic.Tools;

/// <summary>
/// Cross-probing (M4): a click on a wire, label or port plots the net's voltage or digital signal, a click on a part plots its current.
/// The host decides what that means for the results it has.
/// </summary>
public sealed class ProbeTool : SchematicTool
{
    public const string Help = "Click a wire or label to plot its signal, a part to plot its current. Esc to stop.";

    public override string Name => "Probe";

    protected override void OnActivated() => Hint = Help;

    public override void PointerPressed(ToolPointer pointer)
    {
        if (Host.Index is null)
        {
            return;
        }

        var hits = Host.Index.HitTest(pointer.Position, pointer.Tolerance);
        if (hits.Count > 0)
        {
            Host.Probe(hits[0]);
        }
    }
}
