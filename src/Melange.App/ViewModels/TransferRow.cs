using Melange.Core.Units;
using Melange.Results;

namespace Melange.App.ViewModels;

/// <summary>The transfer function of one step, as shown under the plot of a sweep.</summary>
/// <param name="Step">The step's label.</param>
/// <param name="Gain">The gain, a dash when the step failed.</param>
/// <param name="InputResistance">The resistance the source sees.</param>
/// <param name="OutputResistance">The resistance at the output.</param>
public sealed record TransferRow(string Step, string Gain, string InputResistance, string OutputResistance)
{
    public static TransferRow Of(Plot plot, StepRange step)
    {
        ArgumentNullException.ThrowIfNull(plot);
        ArgumentNullException.ThrowIfNull(step);
        return new TransferRow(StepItemViewModel.LabelOf(step), Value(TransferFunctionVectors.Gain), Value(TransferFunctionVectors.InputResistance), Value(TransferFunctionVectors.OutputResistance));

        string Value(string name) => step.Count > 0 && plot.Find(name) is { } vector ? Format(vector, step.Start) : ResponseRow.None;
    }

    /// <summary>The three values of a run without steps.</summary>
    public static IEnumerable<ValueRow> Values(Plot plot)
    {
        ArgumentNullException.ThrowIfNull(plot);
        return plot.Vectors.Where(v => v.Length > 0).Select(v => new ValueRow(v.Name switch
        {
            TransferFunctionVectors.Gain => "Gain",
            TransferFunctionVectors.InputResistance => "Input resistance",
            TransferFunctionVectors.OutputResistance => "Output resistance",
            _ => v.Name,
        }, Format(v, 0)));
    }

    private static string Format(ResultVector vector, int index) =>
        vector.Name != TransferFunctionVectors.Gain && vector[index] >= TransferFunctionVectors.Infinite ? "infinite" : EngineeringNotation.FormatDisplay(vector[index], null, 6) + vector.Unit;
}
