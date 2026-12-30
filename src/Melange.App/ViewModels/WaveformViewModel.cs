using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Controls.Plotting;
using Melange.Controls.Theme;
using Melange.Core.Units;
using Melange.Library;
using Melange.Results;
using Melange.Results.Decimation;

namespace Melange.App.ViewModels;

/// <summary>One argument of a waveform, such as a pulse's rise time.</summary>
public sealed partial class WaveformFieldViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly Func<string, double?>? _evaluate;

    public WaveformFieldViewModel(ParameterDefinition definition, string text, Action changed, Func<string, double?>? evaluate = null, Func<string, int, bool, Completion>? complete = null)
    {
        Definition = definition;
        _changed = changed;
        _evaluate = evaluate;
        Complete = complete;
        (Interpreted, HasError) = ParameterRowViewModel.Interpret(definition, text, evaluate);
        Text = text;
    }

    public ParameterDefinition Definition { get; }

    public string Label => Definition.Unit is { } unit ? $"{Definition.Name} ({unit.Symbol})" : Definition.Name;

    public string Description => Definition.Description;

    /// <summary>Suggests parameters while typing.</summary>
    public Func<string, int, bool, Completion>? Complete { get; }

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    public partial string Interpreted { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasError { get; private set; }

    partial void OnTextChanged(string value)
    {
        (Interpreted, HasError) = ParameterRowViewModel.Interpret(Definition, value, _evaluate);
        _changed();
    }
}

/// <summary>One point of a waveform made of points.</summary>
/// <param name="time">The time field.</param>
/// <param name="value">The value field.</param>
public sealed class WaveformPointViewModel(WaveformFieldViewModel time, WaveformFieldViewModel value)
{
    public WaveformFieldViewModel Time { get; } = time;

    public WaveformFieldViewModel Value { get; } = value;
}

/// <summary>
/// The waveform editor: what a source puts out over time, as fields with a preview. The fields and the SPICE text
/// (<see cref="Text"/>) are two views of the same value, and either can be edited; <see cref="ApplyCommand"/> gives the
/// text back to the part, one undo step.
/// </summary>
public sealed partial class WaveformViewModel : ObservableObject
{
    private readonly Dictionary<WaveformKind, ImmutableList<string>> _remembered = [];
    private Action<string>? _apply;
    private Func<string, double?>? _evaluate;
    private SourceWaveform? _waveform;
    private Unit? _unit;
    private string _original = "";
    private bool _updating;

    /// <summary>The kinds as they are listed, in the order of <see cref="WaveformKind"/>.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["DC", "Pulse", "Sine", "Exponential", "Frequency modulated", "Points"];

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    /// <summary>The chosen kind as an index in <see cref="Kinds"/>; -1 for text that has no fields.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPoints))]
    public partial int KindIndex { get; set; } = -1;

    public bool IsPoints => KindIndex == (int)WaveformKind.Points;

    public ObservableCollection<WaveformFieldViewModel> Fields { get; } = [];

    public ObservableCollection<WaveformPointViewModel> Points { get; } = [];

    /// <summary>The value as SPICE text.</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<PlotTrace> Traces { get; private set; } = [];

    /// <summary>Why there is no preview; null when there is one.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial bool CanApply { get; private set; }

    [ObservableProperty]
    public partial Func<string, int, bool, Completion>? Complete { get; private set; }

    /// <summary>The unit of the values: V or A.</summary>
    public string ValueUnit => _unit?.Symbol ?? "";

    public string TimeLabel => "Time (s)";

    public string ValueLabel => _unit is null ? "Value" : $"Value ({_unit.Symbol})";

    /// <summary>Whether something was changed since it opened.</summary>
    public bool IsChanged => Text.Trim() != _original;

    /// <summary>Opens the editor on a value.</summary>
    /// <param name="part">The part's name, for the title.</param>
    /// <param name="parameter">The parameter, for its unit and its default.</param>
    /// <param name="text">The value; empty for the default.</param>
    /// <param name="apply">Called with the new text when it is applied.</param>
    /// <param name="evaluate">Gives the value of an expression of parameters, for the preview.</param>
    /// <param name="complete">Suggests parameters while typing.</param>
    public void Open(string part, ParameterDefinition parameter, string? text, Action<string> apply, Func<string, double?>? evaluate = null, Func<string, int, bool, Completion>? complete = null)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        _evaluate = evaluate;
        Complete = complete;
        Fields.Clear(); // those of the part before have its parameters
        _apply = apply;
        _unit = parameter.Unit;
        _remembered.Clear();
        _original = (text ?? "").Trim() is { Length: > 0 } given ? given : parameter.Default ?? "";
        Title = $"Waveform of {part}";
        OnPropertyChanged(nameof(ValueUnit));
        OnPropertyChanged(nameof(ValueLabel));
        Text = _original;
        TakeText();
        IsOpen = true;
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        IsOpen = false;
        if (IsChanged)
        {
            _apply?.Invoke(Text.Trim());
        }
    }

    [RelayCommand]
    private void Cancel() => IsOpen = false;

    [RelayCommand]
    private void AddPoint()
    {
        AddRow(Points.Count == 0 ? "0" : "", "");
        TakeFields();
    }

    [RelayCommand]
    private void RemovePoint(WaveformPointViewModel point)
    {
        Points.Remove(point);
        TakeFields();
    }

    partial void OnTextChanged(string value)
    {
        if (!_updating)
        {
            TakeText();
        }
    }

    partial void OnKindIndexChanged(int value)
    {
        if (_updating || value < 0)
        {
            return;
        }

        var kind = (WaveformKind)value;
        if (!_remembered.TryGetValue(kind, out var arguments))
        {
            arguments = Example(kind, Level(_waveform));
        }

        Show(new SourceWaveform(kind, arguments));
        SetText();
        Refresh();
    }

    /// <summary>The value a waveform reaches, so that another kind starts with it.</summary>
    private static string Level(SourceWaveform? waveform)
    {
        var level = waveform is null ? "" : waveform.Arguments.ElementAtOrDefault(waveform.Kind == WaveformKind.Dc ? 0 : 1)?.Trim();
        return level is { Length: > 0 } and not "0" ? level : "1";
    }

    /// <summary>What a newly chosen kind starts with: around 1 ms, with the level of the kind before it.</summary>
    private static ImmutableList<string> Example(WaveformKind kind, string level) => kind switch
    {
        WaveformKind.Pulse => ["0", level, "0", "1u", "1u", "0.5m", "1m"],
        WaveformKind.Sine => ["0", level, "1k"],
        WaveformKind.Exponential => ["0", level, "0", "0.1m", "1m", "0.1m"],
        WaveformKind.FrequencyModulated => ["0", level, "10k", "5", "1k"],
        WaveformKind.Points => ["0", "0", "1m", level, "2m", "0"],
        _ => [level],
    };

    /// <summary>The text was typed: shows it in the fields.</summary>
    private void TakeText()
    {
        Show(SourceWaveform.Parse(Text));
        Refresh();
    }

    /// <summary>A field was typed: shows it in the text.</summary>
    private void TakeFields()
    {
        if (_updating)
        {
            return;
        }

        var kind = (WaveformKind)KindIndex;
        _waveform = new SourceWaveform(kind, kind == WaveformKind.Points
            ? [.. Points.SelectMany(p => new[] { p.Time.Text, p.Value.Text })]
            : [.. Fields.Select(f => f.Text)]);
        _remembered[kind] = _waveform.Arguments;
        SetText();
        Refresh();
    }

    private void SetText()
    {
        _updating = true;
        Text = _waveform?.ToString() ?? "";
        _updating = false;
    }

    /// <summary>Fills the fields; those of the same kind stay, so the keyboard stays where it is.</summary>
    private void Show(SourceWaveform? waveform)
    {
        _updating = true;
        _waveform = waveform;
        KindIndex = waveform is null ? -1 : (int)waveform.Kind;
        IReadOnlyList<ParameterDefinition> definitions = waveform is null ? [] : SourceWaveform.FieldsOf(waveform.Kind, _unit);
        if (!Fields.Select(f => f.Definition).SequenceEqual(definitions))
        {
            Fields.Clear();
            foreach (var definition in definitions)
            {
                Fields.Add(new WaveformFieldViewModel(definition, "", TakeFields, _evaluate, Complete));
            }
        }

        var arguments = waveform?.Arguments ?? [];
        for (var i = 0; i < Fields.Count; i++)
        {
            Fields[i].Text = arguments.ElementAtOrDefault(i) ?? "";
        }

        Points.Clear();
        for (var i = 0; waveform?.Kind == WaveformKind.Points && i + 1 < arguments.Count; i += 2)
        {
            AddRow(arguments[i], arguments[i + 1]);
        }

        if (waveform is not null)
        {
            _remembered[waveform.Kind] = arguments;
        }

        _updating = false;
    }

    private void AddRow(string time, string value) => Points.Add(new WaveformPointViewModel(
        new WaveformFieldViewModel(new("Time", Unit: Unit.Second, Required: true), time, TakeFields, _evaluate, Complete),
        new WaveformFieldViewModel(new("Value", Unit: _unit, Required: true), value, TakeFields, _evaluate, Complete)));

    private void Refresh()
    {
        if (_waveform is null)
        {
            var isWritten = SourceWaveform.IsLTspiceForm(Text);
            Traces = [];
            Message = isWritten ? "This waveform is used as it is written, without a preview." : "This text is not a waveform that Melange knows.";
            CanApply = isWritten;
            return;
        }

        var samples = _waveform.Sample(out var problem, _evaluate);
        Traces = samples is null ? [] : [Trace(samples)];
        Message = problem;
        CanApply = samples is not null
            || (_waveform.UsesParameters && !Fields.Any(f => f.HasError) && !Points.Any(p => p.Time.HasError || p.Value.HasError));
    }

    private static PlotTrace Trace(WaveformSamples samples)
    {
        var source = new TraceSamples(
            new ResultVector("time", VectorKind.Time, new Values(samples.Times)),
            new ResultVector("value", VectorKind.Voltage, new Values(samples.Values)));
        return new PlotTrace("value", TracePalette.Colors[0], MinMaxPyramid.Build(source, CancellationToken.None));
    }

    private sealed class Values(IReadOnlyList<double> values) : IVectorStorage
    {
        public int Length => values.Count;

        public bool IsComplex => false;

        public double GetReal(int index) => values[index];

        public Complex GetComplex(int index) => values[index];
    }
}
