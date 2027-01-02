using Melange.IO;

namespace Melange.Application;

/// <summary>One of the examples that come with Melange (<c>samples/</c> in the repository).</summary>
/// <param name="Title">What it is called in the menu.</param>
/// <param name="Description">What it shows, in a few words.</param>
/// <param name="File">The file to open, relative to the examples folder.</param>
public sealed record Example(string Title, string Description, string File);

/// <summary>
/// The examples next to the program. An update replaces them, so a project is opened as a copy in the user's documents,
/// where changes and runs stay.
/// </summary>
/// <param name="source">The folder with the examples that came with Melange.</param>
/// <param name="copies">Where the user's copies go; made when the first one is opened.</param>
public sealed class ExampleProjects(string source, string copies)
{
    /// <summary>Every example, the simplest first.</summary>
    public static IReadOnlyList<Example> All { get; } =
    [
        Project("rc-lowpass", "RC low-pass", "Transient, AC and the optimizer"),
        Project("transistor-curves", "Transistor curves", "Operating point, DC and temperature sweeps"),
        Project("rlc-resonance", "RLC resonance", "Parameter sweeps and measurements"),
        Project("real-passives", "Real passives", "Parasitics and named expressions"),
        Project("audio-amplifier", "Audio amplifier", "Distortion, noise and tolerances"),
        Project("butterworth-filter", "Butterworth filter", "Blocks inside blocks, with parameters"),
        Project("rf-filter", "RF filter", "S-parameters, on ngspice"),
        Project("opamp-stability", "Op-amp stability", "Loop gain, stability margins and Nyquist plot"),
        Project("control-loop", "Control loop", "PID control of a motor, drawn as function blocks"),
        Project("thermostat", "Thermostat", "Hysteresis, a slew rate and a table, on ngspice"),
        Project("gate-driver", "Gate driver", "Logic parts: an oscillator, a latch and dead time"),
        Project("decade-counter", "Decade counter", "Buses, bus taps and a bus as a number"),
        Project("adc-dac", "ADC and DAC", "A voltage as a number on a bus and back, on ngspice 47"),
        Project("buck-converter", "Buck converter", "Live plot, saved signals and power"),
        Project("digital-buck", "Digital buck converter", "A regulator written in C++, on ngspice 47 with a C++ compiler"),
        Project("sar-adc", "ADC in Verilog", "Control logic that finds a number bit by bit, on ngspice with Verilator"),
        Project("flyback-converter", "Flyback converter", "Coupled inductors and leakage"),
        Project("ring-oscillator", "Ring oscillator", "One block used five times"),
        Project("imported-part", "Imported part", "A SPICE model kept in the project"),
        Project("tunnel-diode", "Tunnel diode", "A Verilog-A model, on ngspice with OpenVAF"),
        Project("current-sink", "Current sink", "Parts from the LTspice library"),
        new("LTspice import", "An LTspice schematic with a block", Path.Combine("ltspice-import", "two-stage-filter.asc")),
    ];

    /// <summary>The examples of this copy of Melange.</summary>
    public static ExampleProjects Installed()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (documents.Length == 0)
        {
            documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        return new ExampleProjects(Path.Combine(AppContext.BaseDirectory, "examples"), Path.Combine(documents, "Melange Examples"));
    }

    /// <summary>The examples whose files are there.</summary>
    public IReadOnlyList<Example> Available => [.. All.Where(e => File.Exists(Path.Combine(source, e.File)))];

    /// <summary>
    /// The file to open for an example, and whether it was copied just now. The user's copy is used again as they left
    /// it. An LTspice schematic is not copied: importing it only reads it.
    /// </summary>
    /// <exception cref="IOException">The copy could not be made.</exception>
    /// <exception cref="UnauthorizedAccessException">The copy could not be made.</exception>
    public (string File, bool Copied) Prepare(Example example)
    {
        ArgumentNullException.ThrowIfNull(example);
        var original = Path.Combine(source, example.File);
        if (!example.File.EndsWith(ProjectStore.ProjectExtension, StringComparison.OrdinalIgnoreCase))
        {
            return (original, false);
        }

        var copy = Path.Combine(copies, example.File);
        if (File.Exists(copy))
        {
            return (copy, false);
        }

        // The project file goes last: a copy that was interrupted is completed the next time. Files already there are the user's.
        var folder = Path.GetDirectoryName(original)!;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).OrderBy(f => f == original))
        {
            var target = Path.Combine(Path.GetDirectoryName(copy)!, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target))
            {
                File.Copy(file, target);
            }
        }

        return (copy, true);
    }

    private static Example Project(string name, string title, string description) =>
        new(title, description, Path.Combine(name, name + ProjectStore.ProjectExtension));
}
