namespace Melange.Simulators.Ngspice;

/// <summary>Diagnostic codes of the ngspice backend.</summary>
public static class NgspiceCodes
{
    public const string UnsupportedAnalysis = "ngspice.unsupported-analysis";
    public const string UnsupportedSweep = "ngspice.unsupported-sweep";
    public const string UnsupportedPart = "ngspice.unsupported-part";
    public const string UnsupportedWaveform = "ngspice.unsupported-waveform";
    public const string UnsupportedDirective = "ngspice.unsupported-directive";
    public const string UnknownSweepSource = "ngspice.unknown-sweep-source";
    public const string UnknownStepSource = "ngspice.unknown-step-source";
    public const string UnknownNoiseSource = "ngspice.unknown-noise-source";
    public const string UnknownNoiseOutput = "ngspice.unknown-noise-output";
    public const string UnknownTransferFunctionSource = "ngspice.unknown-tf-source";
    public const string UnknownTransferFunctionOutput = "ngspice.unknown-tf-output";
    public const string UnknownSave = "ngspice.unknown-save";
    public const string UnknownMeasureVector = "ngspice.unknown-measure-vector";
    public const string NoDigitalResults = "ngspice.no-digital-results";
    public const string UnknownOption = "ngspice.unknown-option";
    public const string MissingModel = "ngspice.missing-model";
    public const string ModelDiffers = "ngspice.model-differs";
    public const string DirectiveConflict = "ngspice.directive-conflict";
    public const string RunsCommands = "ngspice.runs-commands";
    public const string ElementNotWritten = "ngspice.element-not-written";

    /// <summary>The installed version of ngspice is known to give wrong results for something in the netlist.</summary>
    public const string VersionProblem = "ngspice.version-problem";

    /// <summary>A compiled Verilog-A model that this ngspice cannot load.</summary>
    public const string CompiledModel = "ngspice.compiled-model";

    /// <summary>A code block that could not be loaded, or whose code crashed.</summary>
    public const string CodeBlockFailed = "ngspice.code-block-failed";

    /// <summary>A message ngspice wrote to its log.</summary>
    public const string SimulatorMessage = "ngspice.error";
}
