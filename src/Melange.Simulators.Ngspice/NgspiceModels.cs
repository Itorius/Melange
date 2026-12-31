using Melange.Core;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core.Diagnostics;
using Melange.Netlist;

namespace Melange.Simulators.Ngspice;

/// <summary>
/// The lines with the models a circuit uses. ngspice comes without a parts library, so a model is one of its defaults
/// (<c>.model NPN NPN</c>), brought along by an imported part, defined by a directive, or taken from the library of an installed
/// LTspice and written for ngspice (<see cref="LTspiceModelText"/>).
/// </summary>
internal sealed partial class NgspiceModels
{
    private static readonly (string Prefix, string[] Names)[] Defaults =
    [
        ("D", ["D"]),
        ("Q", ["NPN", "PNP"]),
        ("M", ["NMOS", "PMOS"]),
        ("J", ["NJF", "PJF"]),
    ];

    private const string ForTransistors = "1e-5";
    private const string ForSubcircuits = "1e-4";

    // A library gives the same object for the same model, which is written once.
    private static readonly ConditionalWeakTable<LibraryModel, NgspiceModel> Written = [];

    private readonly List<string> _lines = [];
    private readonly Dictionary<ObjectId, string> _innerNames = [];
    private readonly List<Diagnostic> _diagnostics = [];

    public NgspiceModels(NetlistDocument document, IModelLibrary? library)
    {
        var elements = document.Elements.Concat(document.Subcircuits.SelectMany(s => s.Elements)).ToList();
        var directives = document.RawDirectives.Concat(document.Subcircuits.SelectMany(s => s.RawDirectives)).ToList();
        var named = directives.SelectMany(d => FilesOf(d.Text)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        LibraryFiles = library is null ? [] : [.. named.Where(library.HasFile)];

        // A file of the user's can have the model; ngspice reports it when it has not.
        var hasFiles = named.Count > LibraryFiles.Count;
        var missing = ModelReferences.Missing(document).ToList();
        _lines.AddRange(Defaults
            .SelectMany(d => d.Names.Where(n => missing.Exists(m => IsDefault(m) && Is(m, d.Prefix) && m.Model.Equals(n, StringComparison.OrdinalIgnoreCase))))
            .Select(n => $".model {n} {n}"));

        var added = new Dictionary<string, string>();
        foreach (var reference in missing.Where(m => !IsDefault(m)))
        {
            var element = reference.Element;
            var files = ModelReferences.FileOf(element) is { Length: > 0 } own ? [own, .. LibraryFiles] : LibraryFiles;
            var found = files.Select(f => library?.Find(f, reference.Model, isSubcircuit: false)).FirstOrDefault(m => m is not null)
                ?? (hasFiles ? null : library?.Standard(element.Definition.SpicePrefix, reference.Model));
            if (found is not null)
            {
                Add(element, reference.Model, found);
            }
            else if (!hasFiles)
            {
                Report(element, NgspiceCodes.MissingModel, library is null
                    ? $"{element.Designator} uses the model {reference.Model}, which the project does not have. ngspice has no parts library of its own: add the model to the project, or import it. Melange also uses the models of LTspice when it is installed."
                    : $"{element.Designator} uses the model {reference.Model}, which neither the project nor the library of {library.Simulator} has. Add it to the project, or import it.");
            }
        }

        var defined = directives.SelectMany(d => SubcircuitLine().Matches(d.Text)).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var element in elements.Where(e => Is(e, "X") && e.BlockSheet is null && e.Definition.ModelText is null && e.Definition.ModelPath is null))
        {
            if (SubcircuitOf(element) is not { } name)
            {
                continue;
            }

            if (ModelReferences.FileOf(element) is not { Length: > 0 } file)
            {
                // Without a file, a directive has to say where it is.
                if (!defined.Contains(name) && LibraryFiles.Select(f => library!.Find(f, name, isSubcircuit: true)).FirstOrDefault(m => m is not null) is { } listed)
                {
                    AddSubcircuit(element, name, listed);
                }
            }
            else if (library is null)
            {
                Report(element, NgspiceCodes.UnsupportedPart, $"{element.Designator} needs {file} from LTspice's library, which ngspice does not have. Melange uses it when LTspice is installed.");
            }
            else if (library.Find(file, name, isSubcircuit: true) is { } found)
            {
                AddSubcircuit(element, name, found);
            }
            else
            {
                Report(element, NgspiceCodes.UnsupportedPart, $"{element.Designator} needs {name} from {file}, which the library of {library.Simulator} does not have.");
            }
        }

        _lines.AddRange(ModelReferences.Imported(document));
        foreach (var element in elements)
        {
            if (element.Definition.ModelText is { } model && NgspiceSafety.Problem(model()) is { } problem)
            {
                Report(element, NgspiceCodes.RunsCommands, $"The model of {element.Designator} {problem}. Melange does not run it.");
            }
        }

        void AddSubcircuit(NetlistElement element, string name, LibraryModel found)
        {
            Add(element, name, found);
            if (LTspiceModelText.CalledName(name, GivenBy(element).Any()) is var called && called != name)
            {
                _innerNames[element.Origin.Object] = called;
            }
        }

        void Add(NetlistElement element, string name, LibraryModel found)
        {
            if (found.Text is null)
            {
                Report(element, NgspiceCodes.UnsupportedPart, $"The model of {element.Designator} ({name}) is encrypted, so only {library!.Simulator} can read it.");
                return;
            }

            var written = Written.GetValue(found, m => LTspiceModelText.Write(m.Text!));
            if (written.Problem is not null)
            {
                Report(element, NgspiceCodes.UnsupportedPart, $"ngspice cannot simulate {element.Designator}: its model {name} uses {written.Problem}, which works in {library!.Simulator} only.");
                return;
            }

            if (written.Needed.Except(GivenBy(element), StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } parameter)
            {
                Report(element, NgspiceCodes.UnsupportedPart, $"{element.Designator} does not give {parameter}, which its model {name} needs.");
                return;
            }

            if (written.Blocks.FirstOrDefault(b => added.TryGetValue(b.Name, out var other) && other != b.Text) is { } twice)
            {
                Report(element, NgspiceCodes.UnsupportedPart, $"The model {name} of {element.Designator} and that of another part both have a {twice.Name}, but not the same one. ngspice cannot have both in one circuit.");
                return;
            }

            // The same model for another part, or something that both models use.
            var fresh = written.Blocks.Where(b => added.TryAdd(b.Name, b.Text)).ToList();
            if (fresh.Count == 0)
            {
                return;
            }

            Tolerance = Tolerance == ForSubcircuits || Is(element, "X") ? ForSubcircuits : ForTransistors;
            _lines.AddRange(fresh.Select(b => b.Text));
            if (!written.Ignored.IsEmpty)
            {
                _diagnostics.Add(Diagnostic.Warning(NgspiceCodes.ModelDiffers, $"The model {name} of {element.Designator} has parameters that ngspice does not know ({string.Join(", ", written.Ignored)}), so its results can differ from {library!.Simulator}'s.").For(element.Origin.Object));
            }

            if (written.LeavesOutNoise && document.Profile.Analysis is Noise)
            {
                _diagnostics.Add(Diagnostic.Warning(NgspiceCodes.ModelDiffers, $"The noise of {element.Designator} is not in the results: ngspice cannot give its model {name} the noise it has in {library!.Simulator}.").For(element.Origin.Object));
            }
        }

        void Report(NetlistElement element, string code, string message) => _diagnostics.Add(Diagnostic.Error(code, message).For(element.Origin.Object));
    }

    public IReadOnlyList<string> Lines => _lines;

    /// <summary>The subcircuit that the line of a part has to name instead of its own; null when it can stay.</summary>
    public string? InnerNameOf(NetlistElement element) => _innerNames.GetValueOrDefault(element.Origin.Object);

    /// <summary>
    /// The <c>reltol</c> for a circuit with models of LTspice's library; null without one. They need a smaller one than ngspice's own: with that, diodes turn off
    /// late, and some op-amps get a wrong operating point.
    /// </summary>
    /// <remarks>The smaller of the two makes some of the larger subcircuits fail, so it is for single diodes and transistors.</remarks>
    public string? Tolerance { get; private set; }

    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>The files that directives load and that are in LTspice's library: ngspice would not find them, and what the parts need of them is in <see cref="Lines"/>.</summary>
    public IReadOnlyList<string> LibraryFiles { get; }

    /// <summary>A directive's text without the lines that load <see cref="LibraryFiles"/>.</summary>
    public string WithoutLibraryFiles(string directive) => LibraryFiles.Count == 0 ? directive
        : string.Join('\n', directive.Split('\n').Select(l => FilesOf(l).Any(f => LibraryFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) ? "* " + l : l));

    private static IEnumerable<string> FilesOf(string text) =>
        FileLine().Matches(text.ReplaceLineEndings("\n")).Select(m => m.Groups["file"].Value.Trim().Trim('"', '\''));

    /// <summary>The subcircuit an <c>X</c> line names: the last word before its parameters.</summary>
    private static string? SubcircuitOf(NetlistElement element) =>
        WordsOf(element).Skip(1)
            .TakeWhile(w => !w.Contains('=', StringComparison.Ordinal) && !w.Equals("params:", StringComparison.OrdinalIgnoreCase)).LastOrDefault();

    /// <summary>The parameters its line sets.</summary>
    private static IEnumerable<string> GivenBy(NetlistElement element) =>
        WordsOf(element).Where(w => w.Contains('=', StringComparison.Ordinal)).Select(w => w.Split('=')[0]);

    private static List<string> WordsOf(NetlistElement element) =>
        LTspiceScope.Words(EqualsSign().Replace(element.Definition.Render(element.Origin.Object, element.Name, element.Nodes, element.Properties, NgspiceDialect.DialectId).Text ?? "", "="));

    private static bool IsDefault(ModelReference reference) =>
        Defaults.Any(d => Is(reference, d.Prefix) && d.Names.Contains(reference.Model, StringComparer.OrdinalIgnoreCase));

    private static bool Is(ModelReference reference, string prefix) => Is(reference.Element, prefix);

    private static bool Is(NetlistElement element, string prefix) => element.Definition.SpicePrefix.Equals(prefix, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\s*=\s*", RegexOptions.CultureInvariant)]
    private static partial Regex EqualsSign();

    [GeneratedRegex(@"^[ \t]*\.(lib|include|inc)[ \t]+(?<file>[^;\n]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex FileLine();

    [GeneratedRegex(@"^[ \t]*\.subckt[ \t]+(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SubcircuitLine();
}
