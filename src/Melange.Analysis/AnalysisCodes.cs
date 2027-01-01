namespace Melange.Analysis;

/// <summary>Diagnostic codes reported by analysis and profile validation.</summary>
public static class AnalysisCodes
{
    public const string TranStop = "analysis.tran.stop";
    public const string TranStep = "analysis.tran.step";
    public const string TranStart = "analysis.tran.start";
    public const string TranMaxStep = "analysis.tran.max-step";
    public const string AcSweep = "analysis.ac.sweep";
    public const string AcPoints = "analysis.ac.points";
    public const string AcStart = "analysis.ac.start";
    public const string AcStop = "analysis.ac.stop";
    public const string AcList = "analysis.ac.list";
    public const string Tolerance = "analysis.tolerance";
    public const string Optimization = "analysis.optimization";
    public const string NoiseOutput = "analysis.noise.output";
    public const string NoiseSource = "analysis.noise.source";
    public const string TransferFunctionOutput = "analysis.tf.output";
    public const string TransferFunctionSource = "analysis.tf.source";
    public const string DcSource = "analysis.dc.source";
    public const string DcRange = "analysis.dc.range";
    public const string DcIncrement = "analysis.dc.increment";
    public const string DcPoints = "analysis.dc.points";
    public const string ProfileName = "profile.name";
    public const string ProfileAnalysis = "profile.analysis";
    public const string ProfileOption = "profile.option";
    public const string ProfileSave = "profile.save";
    public const string ProfileSweeps = "profile.sweeps";
    public const string MeasurementName = "analysis.meas.name";
    public const string MeasurementVector = "analysis.meas.vector";
    public const string MeasurementValue = "analysis.meas.value";
    public const string MeasurementAnalysis = "analysis.meas.analysis";
    public const string SweepTarget = "analysis.sweep.target";
    public const string SweepSpacing = "analysis.sweep.spacing";
    public const string SweepRange = "analysis.sweep.range";
    public const string SweepIncrement = "analysis.sweep.increment";
    public const string SweepValues = "analysis.sweep.values";
    public const string SweepRuns = "analysis.sweep.runs";
}
