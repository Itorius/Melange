namespace Melange.Results.Spectra;

/// <summary>The weighting put on a stretch of a waveform before its spectrum is taken.</summary>
public enum SpectrumWindow
{
    /// <summary>A good default: narrow peaks that fall off quickly.</summary>
    Hann,

    /// <summary>Peak heights are right between frequency points too, at the price of wide peaks.</summary>
    FlatTop,

    /// <summary>Shows small peaks beside large ones.</summary>
    BlackmanHarris,

    /// <summary>No weighting: only right when the time range holds a whole number of periods.</summary>
    None,
}

/// <summary>How a spectrum is taken.</summary>
/// <param name="Window">The weighting.</param>
/// <param name="Start">Where the time range starts, in seconds; null for the start of the run.</param>
/// <param name="Stop">Where it ends; null for the end of the run.</param>
/// <param name="Fundamental">The frequency distortion is relative to, in Hz; null to find the strongest one.</param>
public sealed record SpectrumSettings(SpectrumWindow Window = SpectrumWindow.Hann, double? Start = null, double? Stop = null, double? Fundamental = null)
{
    public static SpectrumSettings Default { get; } = new();
}
