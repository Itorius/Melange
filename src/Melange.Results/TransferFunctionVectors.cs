namespace Melange.Results;

/// <summary>
/// The results of a transfer function under one set of names. Both simulators call them by what was asked for:
/// <c>Transfer_function</c>, <c>v1#Input_impedance</c> and <c>output_impedance_at_V(out)</c>, or <c>v2#Output_impedance</c> for the current of a source.
/// </summary>
public static class TransferFunctionVectors
{
    public const string Gain = "gain";
    public const string InputResistance = "Rin";
    public const string OutputResistance = "Rout";

    /// <summary>ngspice writes this for a resistance without end, such as that of an ideal current source.</summary>
    public const double Infinite = 1e20;

    private const string InputName = "#input_impedance";

    /// <param name="variables">The simulator's names, in the order of the file.</param>
    /// <param name="storages">Their values.</param>
    internal static List<ResultVector> Of(IReadOnlyList<string> variables, IReadOnlyList<IVectorStorage> storages)
    {
        // The unit of the gain follows from what the other two are of: a source is called V... or I..., and the output at V(...) is a voltage.
        var input = variables.FirstOrDefault(v => Inner(v).EndsWith(InputName, StringComparison.OrdinalIgnoreCase));
        var output = variables.FirstOrDefault(IsOutput);
        var fromCurrent = input is not null && Inner(input).StartsWith("I", StringComparison.OrdinalIgnoreCase);
        var toCurrent = output is not null && !Inner(output).StartsWith("output_impedance_at_v(", StringComparison.OrdinalIgnoreCase);
        var unit = (fromCurrent, toCurrent) switch
        {
            (true, false) => "Ω",
            (false, true) => "S",
            _ => "",
        };
        return [.. variables.Select((v, i) =>
            v == input ? new ResultVector(InputResistance, VectorKind.Other, storages[i], "Ω")
            : v == output ? new ResultVector(OutputResistance, VectorKind.Other, storages[i], "Ω")
            : Inner(v).Equals("transfer_function", StringComparison.OrdinalIgnoreCase) ? new ResultVector(Gain, VectorKind.Other, storages[i], unit)
            : new ResultVector(v, VectorKind.Other, storages[i]))];
    }

    private static bool IsOutput(string name) => Inner(name).Contains("output_impedance", StringComparison.OrdinalIgnoreCase);

    /// <summary>ngspice's raw files have every name in <c>v(...)</c>.</summary>
    private static string Inner(string name) => name.StartsWith("v(", StringComparison.OrdinalIgnoreCase) && name.EndsWith(')') ? name[2..^1] : name;
}
