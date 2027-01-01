using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Results;
using Melange.Results.Decimation;
using Melange.Results.Spectra;

namespace Melange.App.ViewModels;

/// <summary>
/// The spectrum side of a plot. A transient plot and its spectrum are two <see cref="PlotViewModel"/>s with the same
/// traces; whoever shows one is told by <see cref="Replaced"/> to show the other.
/// </summary>
public sealed partial class PlotViewModel
{
    private PlotViewModel? _spectrumView;

    /// <summary>The transient plot this is the spectrum of; for any other plot, itself.</summary>
    public PlotViewModel Waveform { get; }

    /// <summary>The spectra shown; null for a plot straight from the results.</summary>
    public SpectrumPlot? Spectrum { get; }

    /// <summary>The spectrum's settings, kept while they change; null until the spectrum was shown.</summary>
    public SpectrumFormViewModel? SpectrumForm { get; private set; }

    /// <summary>Whether this result has a spectrum to switch to, or is one. Not while the run goes on.</summary>
    public bool CanShowSpectrum => !IsLive && (_canShowSpectrum ??= Spectrum is not null || SpectrumPlot.IsPossible(Plot));

    private bool? _canShowSpectrum;

    /// <summary>Whether the spectrum is shown; setting it switches to the other view (<see cref="Replaced"/>).</summary>
    public bool IsSpectrum
    {
        get => Spectrum is not null;
        set
        {
            if (value != IsSpectrum && CanShowSpectrum)
            {
                Replace(value ? ShowSpectrum(Waveform.SpectrumForm?.Build() ?? SpectrumSettings.Default) : Waveform);
            }

            // The button may have moved by itself.
            OnPropertyChanged();
        }
    }

    /// <summary>Raised on the plot that was shown when another one takes its place, with the same traces.</summary>
    public event EventHandler<PlotViewModel>? Replaced;

    /// <summary>The distortion of <see cref="DistortionItem"/>: a row per selected step.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<DistortionRow> DistortionRows { get; private set; } = [];

    /// <summary>The plotted item the distortion is of.</summary>
    public VectorItemViewModel? DistortionItem
    {
        get => Legend.FirstOrDefault(v => v.Name == _distortionOf) ?? Legend.FirstOrDefault();
        set
        {
            if (value is not null && value.Name != _distortionOf)
            {
                _distortionOf = value.Name;
                Measured = MeasureAsync();
            }
        }
    }

    private string? _distortionOf;

    /// <summary>
    /// The spectrum of this transient plot with its traces, or this plot when it has none. Settings that leave nothing to
    /// show give the spectrum of the whole run.
    /// </summary>
    public PlotViewModel ShowSpectrum(SpectrumSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!CanShowSpectrum)
        {
            return this;
        }

        var waveform = Waveform;
        if (waveform.SpectrumForm is null)
        {
            waveform.SpectrumForm = new SpectrumFormViewModel(settings);
            waveform.SpectrumForm.OnChanged(waveform.OnSpectrumFormChanged);
        }

        if (waveform._spectrumView is { } view && view.Spectrum!.Settings == settings)
        {
            return view;
        }

        var spectrum = SpectrumPlot.Of(waveform.Plot, settings, out var problem) ?? SpectrumPlot.Of(waveform.Plot, SpectrumSettings.Default, out _)!;
        waveform.SpectrumForm.Problem = problem;
        view = new PlotViewModel(spectrum.Plot, new PyramidCache(), waveform, spectrum)
        {
            XLogarithmic = waveform._spectrumView?.XLogarithmic ?? true,
        };
        view.Rename(name => waveform.Find(name)?.DisplayName);
        return waveform._spectrumView = view;
    }

    private void OnSpectrumFormChanged()
    {
        if (_spectrumView is { } shown && SpectrumForm!.Build() is { } settings && settings != shown.Spectrum!.Settings)
        {
            shown.Replace(ShowSpectrum(settings));
        }
    }

    private void Replace(PlotViewModel other)
    {
        if (!ReferenceEquals(other, this))
        {
            other.CopyTraces(this);
            Replaced?.Invoke(this, other);
        }
    }

    /// <summary>Plots what <paramref name="other"/> plots, in its colours, with the same steps.</summary>
    public void CopyTraces(PlotViewModel other)
    {
        ArgumentNullException.ThrowIfNull(other);
        RestoreExpressions(other.Expressions);
        foreach (var gone in _expressions.Where(e => !other.Expressions.Contains(e.Source)).ToList())
        {
            _expressions.Remove(gone);
            gone.IsPlotted = false;
        }

        // A spectrum has no digital signals; they are still there when the waveform is shown again.
        foreach (var item in Legend.Where(v => other.Legend.All(o => o.Name != v.Name) && (v.Vector.Kind != VectorKind.Digital || other.Find(v.Name) is not null)).ToList())
        {
            item.IsPlotted = false;
        }

        foreach (var (step, same) in Steps.Zip(other.Steps))
        {
            step.IsSelected = same.IsSelected;
        }

        ShowsEveryRun = other.ShowsEveryRun;
        if (IsToleranceRun && other.PickedRun is { } run && run.Step.Index < Steps.Count)
        {
            PickedRun = Steps[run.Step.Index];
        }

        foreach (var theirs in other.Legend)
        {
            if (Find(theirs.Name) is { } mine)
            {
                mine.IsPlotted = true;
                mine.Color = theirs.Color;
                mine.IsHidden = theirs.IsHidden;
            }
        }

        Filter = other.Filter;
        CursorVector = other.CursorVector;
        _distortionOf = other._distortionOf;
        OnExpressionsChanged();
        Loaded = RefreshAsync();
    }
}
