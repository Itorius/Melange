using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Melange.App.ViewModels;
using Melange.Controls.Export;
using Melange.Controls.Plotting;

namespace Melange.App.Views;

/// <summary>Shows a <see cref="PlotViewModel"/>: the right side of the results.</summary>
public sealed partial class PlotView : UserControl
{
    private string? _overTrace;
    private string? _overLegend;
    private string? _xUnit;
    private bool _fit;

    public PlotView()
    {
        InitializeComponent();

        // The trace under the pointer, on the plot or in the legend, so the schematic can light up its net.
        Plot.PropertyChanged += (_, e) =>
        {
            if (e.Property == WaveformPlot.HoveredTraceProperty || e.Property == WaveformPlot.HoveredLaneProperty)
            {
                _overTrace = Plot.HoveredTrace?.Name ?? Plot.HoveredLane?.Name;
                UpdateHovered();
            }
            else if (e.Property == WaveformPlot.LanesProperty)
            {
                FitNew(Plot.Lanes?.Count > 0 && ReferenceEquals(Plot.Lanes, (DataContext as PlotViewModel)?.Lanes));
            }
            else if (e.Property == WaveformPlot.CursorTraceProperty || e.Property == WaveformPlot.TracesProperty)
            {
                UpdateCursorVector();
                Nyquist.CursorTrace = Plot.EffectiveCursorTrace;
                FitNew(e.Property == WaveformPlot.TracesProperty && Plot.Traces is { Count: > 0 } traces && ReferenceEquals(traces, (DataContext as PlotViewModel)?.Traces));
            }
        };
        Nyquist.PropertyChanged += (_, e) =>
        {
            if (e.Property == NyquistPlot.HoveredTraceProperty)
            {
                _overTrace = Nyquist.HoveredTrace?.Name;
                UpdateHovered();
            }
        };
        LegendItems.PointerMoved += (_, e) =>
        {
            _overLegend = VectorUnder(e);
            UpdateHovered();
        };
        LegendItems.PointerExited += (_, _) =>
        {
            _overLegend = null;
            UpdateHovered();
        };
        DataContextChanged += (_, _) =>
        {
            (_overTrace, _overLegend) = (null, null);

            // Between time and frequency (a transient and its spectrum) the old view means nothing.
            var unit = (DataContext as PlotViewModel)?.XUnit;
            _fit |= unit is not null && _xUnit is not null && unit != _xUnit;
            _xUnit = unit ?? _xUnit;
            UpdateCursorVector();
        };

        void FitNew(bool isNew)
        {
            if (_fit && isNew)
            {
                _fit = false;
                AutoScaleAll();
            }
        }
    }

    /// <summary>
    /// The readouts go beside a wide plot, which is short of height rather than of width, and below a narrow one.
    /// </summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var beside = e.NewSize.Width >= 560;
        DockPanel.SetDock(Details, beside ? Avalonia.Controls.Dock.Right : Avalonia.Controls.Dock.Bottom);
        Details.MaxWidth = beside ? Math.Clamp(e.NewSize.Width * 0.3, 190, 320) : double.PositiveInfinity;
        Details.MaxHeight = beside ? double.PositiveInfinity : Math.Max(120, e.NewSize.Height * 0.45);
    }

    /// <summary>Fits the plot to its traces, and the one that is not shown now too: for results that are new.</summary>
    public void AutoScaleAll()
    {
        Plot.AutoScale();
        Nyquist.AutoScale();
    }

    /// <summary>Fits the plot to its traces.</summary>
    public void AutoScale()
    {
        if ((DataContext as PlotViewModel)?.ShowsNyquist == true)
        {
            Nyquist.AutoScale();
        }
        else
        {
            Plot.AutoScale();
        }
    }

    /// <summary>Shows the surroundings of -1 on the Nyquist plot, and that plot first when it is not shown.</summary>
    public void ZoomToCriticalPoint()
    {
        if (DataContext is PlotViewModel plot)
        {
            plot.IsNyquist = true;
            Nyquist.ZoomToCriticalPoint();
        }
    }

    /// <summary>The plot as it looks now, for a file.</summary>
    public Picture ToPicture(string title) => DataContext is PlotViewModel plot
        ? plot.ShowsNyquist
            ? Nyquist.ToPicture(title, plot.PictureLegend, plot.PictureNotes)
            : Plot.ToPicture(title, plot.PictureLegend, plot.PictureNotes)
        : throw new InvalidOperationException("Nothing is plotted.");

    /// <summary>The vector whose item is under the pointer in a list of <see cref="VectorItemViewModel"/>s; null for none.</summary>
    internal static string? VectorUnder(PointerEventArgs e) =>
        (e.Source as StyledElement)?.DataContext is VectorItemViewModel item ? item.Name : null;

    private void UpdateCursorVector()
    {
        // While the data context changes, the plot may still have the traces of the previous one.
        if (DataContext is PlotViewModel plot && (Plot.Traces is null || ReferenceEquals(Plot.Traces, plot.Traces)))
        {
            plot.CursorVector = Plot.EffectiveCursorTrace?.Name;
        }
    }

    private void UpdateHovered()
    {
        if (DataContext is PlotViewModel plot)
        {
            plot.HoveredVector = _overLegend ?? _overTrace;
        }
    }
}
