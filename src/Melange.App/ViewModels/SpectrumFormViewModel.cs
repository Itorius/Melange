using CommunityToolkit.Mvvm.ComponentModel;
using Melange.Core.Units;
using Melange.Results.Spectra;

namespace Melange.App.ViewModels;

/// <summary>The settings above a spectrum: its window, the time range and the fundamental.</summary>
public sealed partial class SpectrumFormViewModel : FormViewModel
{
    /// <summary>In the order of <see cref="SpectrumWindow"/>.</summary>
    private static readonly string[] Windows = ["Hann", "Flat top", "Blackman-Harris", "None"];

    public SpectrumFormViewModel(SpectrumSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SetFields(
        [
            new FieldViewModel("window", "Window", FieldKind.Choice, Windows[(int)settings.Window], choices: Windows),
            new FieldViewModel("start", "From", FieldKind.Number, Format(settings.Start), Unit.Second, optional: true, hint: "Start of the run"),
            new FieldViewModel("stop", "To", FieldKind.Number, Format(settings.Stop), Unit.Second, optional: true, hint: "End of the run"),
            new FieldViewModel("fundamental", "Fundamental", FieldKind.Number, Format(settings.Fundamental), Unit.Hertz, optional: true, hint: "Strongest"),
        ]);
    }

    /// <summary>Why the settings cannot be used, and the whole run is shown instead; null when they can.</summary>
    [ObservableProperty]
    public partial string? Problem { get; set; }

    public SpectrumSettings? Build() =>
        IsValid ? new SpectrumSettings((SpectrumWindow)Array.IndexOf(Windows, Text("window")), Optional("start"), Optional("stop"), Optional("fundamental")) : null;
}
