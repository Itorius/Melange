namespace Melange.Netlist;

/// <summary>
/// The models that come with another simulator that is installed, for one that has none of its own
/// (docs/architecture/05-simulators.md, "ngspice"). They are read where they are and never copied into a project.
/// Thread-safe.
/// </summary>
public interface IModelLibrary
{
    /// <summary>What the library belongs to, for messages: <c>LTspice</c>.</summary>
    string Simulator { get; }

    /// <summary>A diode or transistor of the standard models, for a part with this SPICE prefix; null when there is none of this name.</summary>
    LibraryModel? Standard(string spicePrefix, string name);

    /// <summary>Whether the library has a file, named as a symbol or a <c>.lib</c> directive names it.</summary>
    bool HasFile(string file);

    /// <summary>A subcircuit or a model in one of the library's files; null when the file does not have it.</summary>
    LibraryModel? Find(string file, string name, bool isSubcircuit);
}

/// <summary>A model as it is in the library. The same model is always the same object.</summary>
/// <param name="Text">The <c>.subckt</c> or <c>.model</c> with all it refers to; null when it is encrypted.</param>
public sealed record LibraryModel(string? Text);
