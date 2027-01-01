using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Analysis;
using Melange.Core.Units;

namespace Melange.App.ViewModels;

/// <summary>
/// A form of fields whose shape depends on a choice (an analysis type, a sweep spacing, a measurement type). When the
/// shape changes, text already typed into a field with the same key is kept.
/// </summary>
public abstract partial class FormViewModel : ObservableObject
{
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private Action? _changed;

    public ObservableCollection<FieldViewModel> Fields { get; } = [];

    /// <summary>The names of the schematic, for the fields that name a signal or a part.</summary>
    public SchematicSignals? Signals
    {
        get;
        set
        {
            field = value;
            foreach (var shown in Fields)
            {
                shown.Signals = value;
            }
        }
    }

    /// <summary>Whether every field reads correctly.</summary>
    public bool IsValid => Fields.All(f => !f.HasError);

    internal void OnChanged(Action changed) => _changed = changed;

    /// <summary>Text for a field: what was typed before, or <paramref name="fallback"/>.</summary>
    private protected string TextOf(string key, string fallback = "") => _texts.GetValueOrDefault(key, fallback);

    private protected void Remember(string key, string text) => _texts[key] = text;

    /// <summary>Replaces the fields; each change of a field is passed on to the owner.</summary>
    private protected void SetFields(IEnumerable<FieldViewModel> fields)
    {
        foreach (var field in Fields)
        {
            _texts[field.Key] = field.Text;
        }

        Fields.Clear();
        foreach (var field in fields)
        {
            field.OnChanged(() => Changed(field));
            field.Signals = Signals;
            Fields.Add(field);
        }
    }

    private protected FieldViewModel? Field(string key) => Fields.FirstOrDefault(f => f.Key == key);

    private protected string Text(string key) => (Field(key)?.Text ?? "").Trim();

    private protected double Number(string key) => Field(key)?.Number ?? double.NaN;

    private protected double? Optional(string key) => Text(key).Length == 0 ? null : Number(key);

    /// <summary>A field changed: reshape the form when it is the choice that decides its shape, then tell the owner.</summary>
    private protected virtual void Changed(FieldViewModel field) => NotifyOwner();

    private protected void NotifyOwner() => _changed?.Invoke();

    private protected static string Format(double? value) => FieldViewModel.Format(value);
}

/// <summary>The analysis of a profile: its type and that type's settings.</summary>
public sealed class AnalysisFormViewModel : FormViewModel
{
    public const string OperatingPointType = "Operating point";
    public const string DcType = "DC sweep";
    public const string AcType = "AC";
    public const string NoiseType = "Noise";
    public const string TransferFunctionType = "Transfer function";
    public const string SParametersType = "S-parameters";
    public const string TranType = "Transient";

    public static IReadOnlyList<string> Types { get; } = [TranType, AcType, NoiseType, DcType, OperatingPointType, TransferFunctionType, SParametersType];

    private static readonly string[] AcSweeps = ["Decade", "Octave", "Linear", "List"];

    public AnalysisFormViewModel(SimulationAnalysis analysis)
    {
        switch (analysis)
        {
            case Tran t:
                Remember("stop", Format(t.Stop.Value));
                Remember("step", Format(t.Step?.Value));
                Remember("start", Format(t.Start?.Value));
                Remember("maxStep", Format(t.MaxStep?.Value));
                Remember("uic", t.UseInitialConditions ? "true" : "false");
                Remember("startup", t.Startup ? "true" : "false");
                break;
            case Ac ac:
                RememberFrequencies(ac.Sweep, ac.Points, ac.Start, ac.Stop, ac.Frequencies);
                break;
            case Noise noise:
                Remember("output", noise.Output);
                Remember("input", noise.Source);
                RememberFrequencies(noise.Sweep, noise.Points, noise.Start, noise.Stop, noise.Frequencies);
                break;
            case TransferFunction tf:
                Remember("tfoutput", tf.Output);
                Remember("input", tf.Source);
                break;
            case SParameters sp:
                RememberFrequencies(sp.Sweep, sp.Points, sp.Start, sp.Stop, []);
                Remember("noise", sp.Noise ? "true" : "false");
                break;
            case DcSweep dc:
                Remember("source", dc.Source);
                Remember("dcstart", Format(dc.Start));
                Remember("dcstop", Format(dc.Stop));
                Remember("increment", Format(dc.Increment));
                break;
        }

        Type = TypeOf(analysis);
        Reshape();
    }

    /// <summary>The analysis type, one of <see cref="Types"/>.</summary>
    public string Type
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                Reshape();
                NotifyOwner();
            }
        }
    }

    public static string TypeOf(SimulationAnalysis analysis) => analysis switch
    {
        Tran => TranType,
        Ac => AcType,
        Noise => NoiseType,
        TransferFunction => TransferFunctionType,
        SParameters => SParametersType,
        DcSweep => DcType,
        _ => OperatingPointType,
    };

    /// <summary>The analysis the fields describe, or null while one does not read.</summary>
    public SimulationAnalysis? Build()
    {
        if (!IsValid)
        {
            return null;
        }

        return Type switch
        {
            TranType => new Tran(
                new Time(Number("stop")),
                Optional("step") is { } step ? new Time(step) : null,
                Optional("start") is { } start ? new Time(start) : null,
                Optional("maxStep") is { } max ? new Time(max) : null,
                Text("uic") == "true",
                Text("startup") == "true"),
            AcType when IsList => Ac.List(Frequencies),
            AcType => new Ac((AcSweepType)Array.IndexOf(AcSweeps, Text("sweep")), (int)Number("points"), new Frequency(Number("fstart")), new Frequency(Number("fstop"))),
            NoiseType when IsList => Noise.List(Text("output"), Text("input"), Frequencies),
            NoiseType => new Noise(Text("output"), Text("input"), (AcSweepType)Array.IndexOf(AcSweeps, Text("sweep")), (int)Number("points"), new Frequency(Number("fstart")), new Frequency(Number("fstop"))),
            TransferFunctionType => new TransferFunction(Text("tfoutput"), Text("input")),
            SParametersType => new SParameters((AcSweepType)Array.IndexOf(AcSweeps, Text("sweep")), (int)Number("points"), new Frequency(Number("fstart")), new Frequency(Number("fstop")), Text("noise") == "true"),
            DcType => new DcSweep(Text("source"), Number("dcstart"), Number("dcstop"), Number("increment")),
            _ => new OperatingPoint(),
        };
    }

    private bool IsList => Text("sweep") == AcSweeps[(int)AcSweepType.List];

    private IEnumerable<Frequency> Frequencies => Field("frequencies")!.Numbers.Select(f => new Frequency(f));

    private protected override void Changed(FieldViewModel field)
    {
        if (field.Key == "sweep")
        {
            foreach (var shown in Fields)
            {
                Remember(shown.Key, shown.Text);
            }

            Reshape();
        }

        base.Changed(field);
    }

    private void RememberFrequencies(AcSweepType sweep, int points, Frequency start, Frequency stop, IReadOnlyList<Frequency> list)
    {
        Remember("sweep", AcSweeps[(int)sweep]);
        if (sweep == AcSweepType.List)
        {
            Remember("frequencies", string.Join(", ", list.Select(f => Format(f.Value))));
            return;
        }

        Remember("points", points.ToString(CultureInfo.InvariantCulture));
        Remember("fstart", Format(start.Value));
        Remember("fstop", Format(stop.Value));
    }

    private FieldViewModel[] FrequencySweep(bool lists = true) => lists && TextOf("sweep") == AcSweeps[(int)AcSweepType.List] ?
    [
        new("sweep", "Sweep", FieldKind.Choice, TextOf("sweep"), choices: AcSweeps),
        new("frequencies", "Frequencies", FieldKind.NumberList, TextOf("frequencies", "1k, 10k, 100k"), Unit.Hertz),
    ] :
    [
        new("sweep", "Sweep", FieldKind.Choice, !lists && TextOf("sweep") == AcSweeps[(int)AcSweepType.List] ? "Decade" : TextOf("sweep", "Decade"), choices: lists ? AcSweeps : AcSweeps[..(int)AcSweepType.List]),
        new("points", "Points", FieldKind.Integer, TextOf("points", "100"), hint: "Per decade or octave, or in total for a linear sweep"),
        new("fstart", "Start frequency", FieldKind.Number, TextOf("fstart", "1"), Unit.Hertz),
        new("fstop", "Stop frequency", FieldKind.Number, TextOf("fstop", "1M"), Unit.Hertz),
    ];

    private void Reshape()
    {
        SetFields(Type switch
        {
            TranType =>
            [
                new FieldViewModel("stop", "Stop time", FieldKind.Number, TextOf("stop", "10m"), Unit.Second),
                new FieldViewModel("step", "Time step", FieldKind.Number, TextOf("step"), Unit.Second, optional: true),
                new FieldViewModel("start", "Save data from", FieldKind.Number, TextOf("start"), Unit.Second, optional: true, hint: "From the start"),
                new FieldViewModel("maxStep", "Largest step", FieldKind.Number, TextOf("maxStep"), Unit.Second, optional: true),
                new FieldViewModel("uic", "Skip the initial operating point (uic)", FieldKind.Toggle, TextOf("uic", "false")),
                new FieldViewModel("startup", "Ramp the sources up from zero (startup)", FieldKind.Toggle, TextOf("startup", "false")),
            ],
            AcType => FrequencySweep(),
            NoiseType =>
            [
                new FieldViewModel("output", "Output", FieldKind.Text, TextOf("output", "V(out)"), hint: "Where to measure the noise: V(out), or V(a,b) between two nets") { Signal = SignalUse.Voltage },
                new FieldViewModel("input", "Input source", FieldKind.Text, TextOf("input", TextOf("source", "V1")), hint: "The source the noise is referred to, such as V1") { Signal = SignalUse.Source },
                .. FrequencySweep(),
            ],
            TransferFunctionType =>
            [
                new FieldViewModel("tfoutput", "Output", FieldKind.Text, TextOf("tfoutput", TextOf("output", "V(out)")), hint: "A voltage, V(out) or V(a,b), or the current of a voltage source, I(V2)") { Signal = SignalUse.Output },
                new FieldViewModel("input", "Input source", FieldKind.Text, TextOf("input", TextOf("source", "V1")), hint: "The source that drives the circuit, such as V1") { Signal = SignalUse.Source },
            ],
            SParametersType =>
            [
                .. FrequencySweep(lists: false),
                new FieldViewModel("noise", "Noise figure (two ports)", FieldKind.Toggle, TextOf("noise", "false")),
            ],
            DcType =>
            [
                new FieldViewModel("source", "Source", FieldKind.Text, TextOf("source", "V1"), hint: "A voltage or current source, such as V1, or temp for the temperature") { Signal = SignalUse.Source },
                new FieldViewModel("dcstart", "Start", FieldKind.Number, TextOf("dcstart", "0")),
                new FieldViewModel("dcstop", "Stop", FieldKind.Number, TextOf("dcstop", "5")),
                new FieldViewModel("increment", "Increment", FieldKind.Number, TextOf("increment", "100m")),
            ],
            _ => [],
        });
    }
}

/// <summary>One sweep (<c>.step</c>) of a profile.</summary>
public sealed class SweepFormViewModel : FormViewModel
{
    public const string ParameterTarget = "Parameter";
    public const string SourceTarget = "Source";

    private static readonly string[] Targets = [ParameterTarget, SourceTarget];
    private static readonly string[] Spacings = ["Linear", "Decade", "Octave", "List"];

    public SweepFormViewModel(ParameterSweep sweep)
    {
        Remember("kind", sweep.Kind == SweepTargetKind.Source ? SourceTarget : ParameterTarget);
        Remember("target", sweep.Target);
        Remember("spacing", Spacings[(int)sweep.Spacing]);
        if (sweep.Spacing == SweepSpacing.List)
        {
            Remember("values", string.Join(", ", sweep.Values.Select(v => Format(v))));
        }
        else
        {
            Remember("start", Format(sweep.Start));
            Remember("stop", Format(sweep.Stop));
            Remember(sweep.Spacing == SweepSpacing.Linear ? "increment" : "points", sweep.Spacing == SweepSpacing.Linear
                ? Format(sweep.Increment)
                : sweep.PointsPerInterval.ToString(CultureInfo.InvariantCulture));
        }

        Reshape(TextOf("spacing"));
    }

    /// <summary>A new sweep: a parameter swept over a list.</summary>
    public static ParameterSweep Default => ParameterSweep.List(SweepTargetKind.Parameter, "R", [1e3, 2e3, 5e3]);

    public ParameterSweep? Build()
    {
        if (!IsValid)
        {
            return null;
        }

        var kind = Text("kind") == SourceTarget ? SweepTargetKind.Source : SweepTargetKind.Parameter;
        var target = Text("target");
        return Text("spacing") switch
        {
            "List" => ParameterSweep.List(kind, target, Field("values")!.Numbers),
            "Linear" => ParameterSweep.Linear(kind, target, Number("start"), Number("stop"), Number("increment")),
            var log => ParameterSweep.Logarithmic(kind, target, log == "Decade" ? SweepSpacing.Decade : SweepSpacing.Octave, Number("start"), Number("stop"), (int)Number("points")),
        };
    }

    private protected override void Changed(FieldViewModel field)
    {
        if (field.Key == "spacing")
        {
            Reshape(field.Text);
        }
        else if (field.Key == "kind" && Field("target") is { } target)
        {
            target.Signal = UseOf(field.Text);
        }

        base.Changed(field);
    }

    private static SignalUse UseOf(string kind) => kind == SourceTarget ? SignalUse.Source : SignalUse.Parameter;

    private void Reshape(string spacing)
    {
        var fields = new List<FieldViewModel>
        {
            new("kind", "Sweep", FieldKind.Choice, Field("kind")?.Text ?? TextOf("kind", ParameterTarget), choices: Targets),
            new("target", "Name", FieldKind.Text, Field("target")?.Text ?? TextOf("target"), hint: "A .param name, or a source such as V1 (temp for the temperature)") { Signal = UseOf(Field("kind")?.Text ?? TextOf("kind")) },
            new("spacing", "Values", FieldKind.Choice, spacing, choices: Spacings),
        };
        fields.AddRange(spacing switch
        {
            "List" => [new FieldViewModel("values", "List", FieldKind.NumberList, TextOf("values", "1k, 2k, 5k"))],
            "Linear" =>
            [
                new FieldViewModel("start", "From", FieldKind.Number, TextOf("start", "1")),
                new FieldViewModel("stop", "To", FieldKind.Number, TextOf("stop", "10")),
                new FieldViewModel("increment", "Step", FieldKind.Number, TextOf("increment", "1")),
            ],
            _ =>
            [
                new FieldViewModel("start", "From", FieldKind.Number, TextOf("start", "1")),
                new FieldViewModel("stop", "To", FieldKind.Number, TextOf("stop", "10")),
                new FieldViewModel("points", spacing == "Decade" ? "Points per decade" : "Points per octave", FieldKind.Integer, TextOf("points", "5")),
            ],
        });
        SetFields(fields);
    }
}

/// <summary>One measurement (<c>.meas</c>) of a profile: its name, type, and that type's settings.</summary>
public sealed class MeasurementFormViewModel : FormViewModel
{
    public const string ValueAt = "Value at";
    public const string ValueWhen = "Value when";
    public const string Interval = "Time between";

    public static IReadOnlyList<string> Types { get; } = ["Average", "RMS", "Minimum", "Maximum", "Peak to peak", "Integral", ValueAt, ValueWhen, Interval];

    private static readonly string[] Edges = ["Rising", "Falling", "Either way"];

    private readonly string _signal;

    /// <param name="measurement">The measurement.</param>
    /// <param name="signal">What a field for a signal starts with.</param>
    public MeasurementFormViewModel(Measurement measurement, string signal = "V(out)")
    {
        _signal = signal;
        Remember("name", measurement.Name);
        switch (measurement)
        {
            case RangeMeasurement range:
                Remember("type", Types[(int)range.Statistic]);
                Remember("vector", range.Vector);
                Remember("from", Format(range.From));
                Remember("to", Format(range.To));
                break;
            case ValueAtMeasurement at:
                Remember("type", ValueAt);
                Remember("vector", at.Vector);
                Remember("at", Format(at.At));
                break;
            case ValueWhenMeasurement valueWhen:
                Remember("type", ValueWhen);
                Remember("vector", valueWhen.Vector);
                RememberCrossing("when", valueWhen.When);
                break;
            case IntervalMeasurement interval:
                Remember("type", Interval);
                RememberCrossing("trig", interval.Trigger);
                RememberCrossing("targ", interval.Target);
                break;
        }

        Reshape(TextOf("type"));
    }

    /// <summary>A new measurement: the largest value of a signal.</summary>
    public static Measurement Default(string name) => new RangeMeasurement(name, RangeStatistic.Max, "V(out)");

    public Measurement? Build()
    {
        if (!IsValid)
        {
            return null;
        }

        var name = Text("name");
        var type = Text("type");
        var statistic = Array.IndexOf(Types.ToArray(), type);
        return type switch
        {
            ValueAt => new ValueAtMeasurement(name, Text("vector"), Optional("at")),
            ValueWhen => new ValueWhenMeasurement(name, Text("vector"), Crossing("when")),
            Interval => new IntervalMeasurement(name, Crossing("trig"), Crossing("targ")),
            _ => new RangeMeasurement(name, (RangeStatistic)statistic, Text("vector"), Optional("from"), Optional("to")),
        };
    }

    private protected override void Changed(FieldViewModel field)
    {
        if (field.Key == "type")
        {
            Reshape(field.Text);
        }

        base.Changed(field);
    }

    private void RememberCrossing(string prefix, Crossing crossing)
    {
        Remember($"{prefix}.vector", crossing.Vector);
        Remember($"{prefix}.level", Format(crossing.Level));
        Remember($"{prefix}.edge", Edges[(int)crossing.Edge]);
        Remember($"{prefix}.count", crossing.Occurrence is { } n ? n.ToString(CultureInfo.InvariantCulture) : "last");
    }

    private Crossing Crossing(string prefix)
    {
        var count = Text($"{prefix}.count");
        return new Crossing(
            Text($"{prefix}.vector"),
            Number($"{prefix}.level"),
            (CrossingEdge)Array.IndexOf(Edges, Text($"{prefix}.edge")),
            count.Equals("last", StringComparison.OrdinalIgnoreCase) ? null : int.Parse(count, CultureInfo.InvariantCulture));
    }

    private IEnumerable<FieldViewModel> CrossingFields(string prefix, string what) =>
    [
        new($"{prefix}.vector", $"{what}: signal", FieldKind.Text, TextOf($"{prefix}.vector", _signal)) { Signal = SignalUse.Signal },
        new($"{prefix}.level", $"{what}: crosses", FieldKind.Number, TextOf($"{prefix}.level", "0")),
        new($"{prefix}.edge", $"{what}: going", FieldKind.Choice, TextOf($"{prefix}.edge", "Rising"), choices: Edges),
        new($"{prefix}.count", $"{what}: which crossing", FieldKind.Occurrence, TextOf($"{prefix}.count", "1"), hint: "1 for the first, or last"),
    ];

    private void Reshape(string type)
    {
        var fields = new List<FieldViewModel>
        {
            new("name", "Name", FieldKind.Text, Field("name")?.Text ?? TextOf("name")),
            new("type", "Measure", FieldKind.Choice, type, choices: Types),
        };
        fields.AddRange(type switch
        {
            ValueAt =>
            [
                new FieldViewModel("vector", "Signal", FieldKind.Text, TextOf("vector", _signal)) { Signal = SignalUse.Signal },
                new FieldViewModel("at", "At", FieldKind.Number, TextOf("at"), optional: true, hint: "Time, frequency or sweep value; empty for an operating point"),
            ],
            ValueWhen => [new FieldViewModel("vector", "Signal", FieldKind.Text, TextOf("vector", _signal)) { Signal = SignalUse.Signal }, .. CrossingFields("when", "When")],
            Interval => [.. CrossingFields("trig", "From"), .. CrossingFields("targ", "To")],
            _ =>
            [
                new FieldViewModel("vector", "Signal", FieldKind.Text, TextOf("vector", _signal)) { Signal = SignalUse.Signal },
                new FieldViewModel("from", "From", FieldKind.Number, TextOf("from"), optional: true, hint: "From the start"),
                new FieldViewModel("to", "To", FieldKind.Number, TextOf("to"), optional: true, hint: "To the end"),
            ],
        });
        SetFields(fields);
    }
}
