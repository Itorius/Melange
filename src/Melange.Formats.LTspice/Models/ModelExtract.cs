using System.Text;

namespace Melange.Formats.LTspice.Models;

/// <summary>
/// Takes one part out of a model file, with everything it refers to. LTspice stops at a subcircuit that is defined twice,
/// and manufacturers use the same names for the building blocks in all their files, so two of their parts could not be in
/// one circuit if the files were loaded whole. Here the building blocks go inside the part's own <c>.subckt</c>, where
/// only it sees them. (Checked with LTspice 26.2.1.)
/// </summary>
/// <param name="libraries">The file and those it includes; the first definition of a name counts.</param>
public sealed class ModelExtract(IReadOnlyList<ModelLibrary> libraries)
{
    private static readonly char[] Separators = [' ', '\t', '\n', ',', '(', ')', '{', '}', '[', ']', '=', '"', '\''];
    private static readonly char[] Operators = ['+', '-', '*', '/', '<', '>', '?', ':', '&', '|', '!', '^', '~'];

    /// <summary>A subcircuit, with the names that mean something of its own inside it; or a model, parameter or function.</summary>
    private sealed record Definition(string Text, IReadOnlyList<string>? Inner)
    {
        public bool IsSubcircuit => Inner is not null;
    }

    private readonly Lazy<Dictionary<string, List<Definition>>> _definitions = new(() =>
    {
        var definitions = new Dictionary<string, List<Definition>>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in libraries)
        {
            foreach (var subcircuit in library.Subcircuits)
            {
                Add(subcircuit.Name, new Definition(subcircuit.Text, subcircuit.Inner));
            }

            foreach (var shared in library.Shared)
            {
                var definition = new Definition(shared.Text, null);
                foreach (var name in shared.Names)
                {
                    Add(name, definition);
                }
            }
        }

        return definitions;

        // A subcircuit and a model may share a name: an X line means the one, a D line the other.
        void Add(string name, Definition definition)
        {
            if (!definitions.TryGetValue(name, out var same))
            {
                definitions[name] = same = [];
            }

            if (!same.Exists(d => d.IsSubcircuit == definition.IsSubcircuit))
            {
                same.Add(definition);
            }
        }
    });

    /// <summary>The <c>.subckt</c> with what it needs inside it.</summary>
    public string Subcircuit(SubcircuitEntry subcircuit) =>
        Inside(subcircuit.Text, Needed(new Definition(subcircuit.Text, subcircuit.Inner), subcircuit.Name));

    /// <summary>The <c>.model</c>, after what it refers to: parameters, or the model it is a variant of (<c>ako:</c>).</summary>
    public string Model(string name)
    {
        var own = _definitions.Value[name].Find(d => !d.IsSubcircuit)!;
        return string.Join('\n', Needed(own, name).Append(own.Text));
    }

    /// <summary>Reads a model file. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be read.</summary>
    public static ModelLibrary ReadLibrary(string path) => ModelLibraryReader.Read(LTspiceText.Decode(File.ReadAllBytes(path)), path);

    /// <summary>The files that a model file includes, also through others, as far as they are there; and the names of those that are not.</summary>
    public static (IReadOnlyList<ModelLibrary> Included, IReadOnlyList<string> Missing) IncludedBy(string path, ModelLibrary library)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(library);
        var files = new List<(string Path, ModelLibrary Library)> { (path, library) };
        var missing = new List<string>();
        for (var i = 0; i < files.Count; i++)
        {
            foreach (var include in files[i].Library.Includes)
            {
                // Paths are relative to the file they are in, as in LTspice. Absolute ones are of the maker's computer, and one to
                // a server would make Windows sign in there.
                var relative = include.Replace('\\', '/');
                var file = relative.StartsWith('/') || Path.IsPathRooted(relative) ? null : Path.GetFullPath(relative, Path.GetDirectoryName(files[i].Path)!);
                if (file is null || !File.Exists(file))
                {
                    missing.Add(include);
                }
                else if (!files.Exists(f => f.Path.Equals(file, StringComparison.OrdinalIgnoreCase)))
                {
                    files.Add((file, ReadLibrary(file)));
                }
            }
        }

        return ([.. files.Skip(1).Select(f => f.Library)], [.. missing.Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>A subcircuit with definitions added before its <c>.ends</c>, which is the last line of its text.</summary>
    private static string Inside(string subcircuit, IReadOnlyCollection<string> definitions)
    {
        if (definitions.Count == 0)
        {
            return subcircuit;
        }

        var end = subcircuit.LastIndexOf('\n') + 1;
        return new StringBuilder(subcircuit, 0, end, subcircuit.Length)
            .AppendJoin('\n', definitions)
            .Append('\n')
            .Append(subcircuit, end, subcircuit.Length - end)
            .ToString();
    }

    /// <summary>The definitions a part refers to, and those they refer to in turn. A name that only looks like a reference does no harm.</summary>
    private List<string> Needed(Definition part, string name)
    {
        // What the part defines itself hides what the file defines under that name.
        var hidden = new HashSet<string>(part.Inner ?? [], StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<Definition>(_definitions.Value.GetValueOrDefault(name)?.Where(d => d.IsSubcircuit == part.IsSubcircuit) ?? [], ReferenceEqualityComparer.Instance);
        var needed = new List<string>();
        var pending = new Queue<Definition>([part]);
        while (pending.TryDequeue(out var next))
        {
            var inner = new HashSet<string>(next.Inner ?? [], StringComparer.OrdinalIgnoreCase);
            var own = new List<string>();
            foreach (var word in Words(next.Text).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (inner.Contains(word) || !_definitions.Value.TryGetValue(word, out var found))
                {
                    continue;
                }

                foreach (var definition in found.Where(d => part.IsSubcircuit || !d.IsSubcircuit))
                {
                    // A building block that means the file's DX must not get the DX of the part it is put into.
                    if (hidden.Contains(word))
                    {
                        if (next.IsSubcircuit && definition != next && !own.Contains(definition.Text))
                        {
                            own.Add(definition.Text);
                        }
                    }
                    else if (seen.Add(definition))
                    {
                        pending.Enqueue(definition);
                    }
                }
            }

            if (next != part)
            {
                needed.Add(Inside(next.Text, own));
            }
        }

        return needed;
    }

    /// <summary>What can be a name in a text without its comments. Names can have operators in them (<c>LM358/NS</c>), so the words are taken whole and in pieces.</summary>
    private static IEnumerable<string> Words(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimStart();
            if (line.StartsWith('*'))
            {
                continue;
            }

            var comment = line.IndexOf(';', StringComparison.Ordinal);
            foreach (var word in (comment < 0 ? line : line[..comment]).Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                yield return word;
                if (word.IndexOfAny(Operators) >= 0)
                {
                    foreach (var piece in word.Split(Operators, StringSplitOptions.RemoveEmptyEntries))
                    {
                        yield return piece;
                    }
                }
            }
        }
    }
}
