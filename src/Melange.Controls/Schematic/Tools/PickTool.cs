using Melange.Core;

namespace Melange.Controls.Schematic.Tools;

/// <summary>
/// One click on the sheet that answers a question elsewhere: which wire or part a field is about. The selection stays
/// as it is, and Esc or another tool cancels.
/// </summary>
/// <param name="help">What to click, for the status bar.</param>
/// <param name="target">What an object can be used as; <see cref="ProbeTarget.Nothing"/> when it cannot be used.</param>
/// <param name="picked">Gets the object that was clicked.</param>
/// <param name="ended">Called once when the tool is done, whether something was picked or not.</param>
public sealed class PickTool(string help, Func<ObjectId, ProbeTarget> target, Action<ObjectId> picked, Action ended) : SchematicTool
{
    public override string Name => "Pick";

    protected override void OnActivated() => Hint = help;

    protected override void OnDeactivated() => ended();

    /// <summary>The first of the objects under the pointer that can be used, and as what.</summary>
    public (ObjectId? Id, ProbeTarget Target) Choose(IReadOnlyList<ObjectId> hits)
    {
        ArgumentNullException.ThrowIfNull(hits);
        foreach (var id in hits)
        {
            if (target(id) is var found and not (ProbeTarget.None or ProbeTarget.Nothing))
            {
                return (id, found);
            }
        }

        return (null, ProbeTarget.Nothing);
    }

    public override void PointerPressed(ToolPointer pointer)
    {
        if (Host.Index is null)
        {
            return;
        }

        if (Choose(Host.Index.HitTest(pointer.Position, pointer.Tolerance)).Id is { } id)
        {
            picked(id);
            Host.EndTool();
        }
        else
        {
            Hint = $"Nothing to use there. {help}";
        }
    }
}
