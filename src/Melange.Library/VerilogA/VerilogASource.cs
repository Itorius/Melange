using System.Collections.Immutable;
using System.Globalization;

namespace Melange.Library.VerilogA;

/// <summary>What a Verilog-A source holds.</summary>
/// <param name="Modules">Its modules, each with one name once.</param>
/// <param name="Files">The file and those it includes, with names from the folder that holds them all. The file itself is first.</param>
/// <param name="Missing">The files it includes that are not there.</param>
public sealed record VerilogASource(ImmutableArray<VerilogAModule> Modules, ImmutableArray<VerilogAFile> Files, ImmutableArray<string> Missing)
{
    /// <summary>The extensions of a source.</summary>
    public static readonly ImmutableArray<string> Extensions = [".va", ".vams"];

    // The largest published models have some hundred files of together a few megabytes.
    private const int MaxFiles = 500;

    /// <summary>
    /// Reads a file and those it includes. It understands enough of the language for the pins and parameters of its modules, and leaves
    /// mistakes to the compiler.
    /// </summary>
    /// <param name="path">The full path of the file.</param>
    /// <param name="read">Gives the text of the file with a full path; null when there is no such file.</param>
    /// <exception cref="InvalidDataException">It can't be read as a model; the message ends a sentence about the file.</exception>
    public static VerilogASource Read(string path, Func<string, string?> read)
    {
        path = Path.GetFullPath(path);
        var texts = new List<(string Path, string Text)> { (path, read(path) ?? throw new InvalidDataException("it can't be read")) };
        var missing = new List<string>();
        var tokens = VerilogAPreprocessor.Run(path, texts[0].Text, (from, name) =>
        {
            // The compiler looks next to the file that asks, and then among its own.
            var included = name.Length > 0 && !Path.IsPathRooted(name) && !name.Contains(':', StringComparison.Ordinal) && !name.Contains('\0', StringComparison.Ordinal)
                ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(from)!, name.Replace('\\', '/')))
                : null;
            if (included is not null && texts.FirstOrDefault(t => t.Path == included) is { Path: not null } known)
            {
                return known;
            }

            if (included is not null && read(included) is { } text)
            {
                if (texts.Count >= MaxFiles)
                {
                    throw new InvalidDataException($"it includes more than {MaxFiles} files");
                }

                texts.Add((included, text));
                return (included, text);
            }

            if (!VerilogAPreprocessor.IsStandard(name) && !missing.Contains(name))
            {
                missing.Add(name);
            }

            return null;
        });

        var root = Path.GetDirectoryName(path)!;
        while (texts.Any(t => !IsIn(root, t.Path)) && Path.GetDirectoryName(root) is { } parent)
        {
            root = parent;
        }

        return new VerilogASource(
            Scan(tokens),
            [.. texts.Select(t => new VerilogAFile(Path.GetRelativePath(root, t.Path).Replace('\\', '/'), t.Text))],
            [.. missing]);
    }

    /// <summary>Reads source that is not on disk, such as that of a part in a project.</summary>
    public static VerilogASource Read(ImmutableArray<VerilogAFile> files)
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "model"));
        var byPath = files.ToDictionary(f => Path.GetFullPath(Path.Combine(root, f.Name)), f => f.Text, StringComparer.Ordinal);
        return Read(Path.Combine(root, files[0].Name), p => byPath.GetValueOrDefault(p));
    }

    private static bool IsIn(string folder, string path) =>
        !Path.GetRelativePath(folder, path).Split('/', '\\').Contains("..") && !Path.IsPathRooted(Path.GetRelativePath(folder, path));

    private static ImmutableArray<VerilogAModule> Scan(List<Token> tokens)
    {
        var modules = ImmutableArray.CreateBuilder<VerilogAModule>();
        var reader = new Reader(tokens);
        while (reader.Next() is { } token)
        {
            if (token is { Kind: VerilogAToken.Word, Value: "module" or "macromodule" } && reader.Module() is { } module && modules.All(m => m.Name != module.Name))
            {
                modules.Add(module);
            }
        }

        return modules.ToImmutable();
    }

    private sealed class Reader(List<Token> tokens)
    {
        private readonly Dictionary<string, string> _attributes = new(StringComparer.Ordinal);
        private int _at;

        /// <summary>The next token, after the attributes before it, which count for it alone.</summary>
        public Token? Next()
        {
            _attributes.Clear();
            while (_at < tokens.Count && tokens[_at].Is("(*"))
            {
                _at++;
                Attributes();
            }

            return _at < tokens.Count ? tokens[_at++] : null;
        }

        private void Attributes()
        {
            string? name = null;
            while (_at < tokens.Count && tokens[_at] is var token && !token.Is("*)"))
            {
                _at++;
                if (token.Is(","))
                {
                    name = null;
                }
                else if (name is null)
                {
                    name = token.Value;
                }
                else if (!token.Is("="))
                {
                    _attributes[name] = _attributes.GetValueOrDefault(name) + token.Value;
                }
            }

            _at++;
        }

        private string Attribute(params ReadOnlySpan<string> names)
        {
            foreach (var name in names)
            {
                if (_attributes.TryGetValue(name, out var value))
                {
                    return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                }
            }

            return "";
        }

        public VerilogAModule? Module()
        {
            var description = Attribute("desc", "description");
            if (_at >= tokens.Count || tokens[_at].Kind != VerilogAToken.Word)
            {
                return null;
            }

            var name = tokens[_at++].Value;
            string? problem = null;
            var ports = ImmutableArray.CreateBuilder<string>();
            if (_at < tokens.Count && tokens[_at].Is("("))
            {
                _at++;
                string? last = null;
                while (Next() is { } token && !token.Is(";"))
                {
                    if (token.Is("["))
                    {
                        problem = "has pins with more than one wire, which Melange can't draw";
                    }

                    if (token.Is(",") || token.Is(")"))
                    {
                        if (last is not null)
                        {
                            ports.Add(last);
                        }

                        last = null;
                    }
                    else if (token.Kind == VerilogAToken.Word)
                    {
                        // The direction and the discipline may come first.
                        last = token.Value;
                    }
                }
            }

            var parameters = new List<VerilogAParameter>();
            var lists = ImmutableArray.CreateBuilder<string>();
            while (Next() is { } token && token is not { Kind: VerilogAToken.Word, Value: "endmodule" })
            {
                if (token is { Kind: VerilogAToken.Word, Value: "parameter" })
                {
                    Parameters(parameters, lists);
                }
            }

            problem ??= ports.Count == 0 ? "has no pins"
                : !VerilogAModel.IsName(name) ? "has a name that a simulator can't take"
                : ports.Distinct(StringComparer.Ordinal).Count() != ports.Count ? "has two pins with one name"
                : null;
            return new VerilogAModule(name, ports.ToImmutable(), [.. parameters], description) { Lists = lists.ToImmutable(), Problem = problem };
        }

        private void Parameters(List<VerilogAParameter> parameters, ImmutableArray<string>.Builder lists)
        {
            var unit = Attribute("units", "unit");
            var description = Attribute("desc", "description");
            var isInstance = Attribute("type") == "instance";
            VerilogAType? type = null;
            var isList = false;
            while (_at < tokens.Count)
            {
                var token = tokens[_at++];
                if (token.Is("[") || token.Is("]") || token.Kind == VerilogAToken.Number || token.Is(":"))
                {
                    isList = true;
                    continue;
                }

                if (token.Kind != VerilogAToken.Word)
                {
                    return;
                }

                if (token.Value is "real" or "integer" or "string" or "realtime" && type is null)
                {
                    type = token.Value switch { "integer" => VerilogAType.Integer, "string" => VerilogAType.Text, _ => VerilogAType.Real };
                    continue;
                }

                var isThisList = isList;
                while (_at < tokens.Count && !tokens[_at].Is("=") && !tokens[_at].Is(",") && !tokens[_at].Is(";"))
                {
                    isThisList = true;
                    _at++;
                }

                var value = new List<Token>();
                var isValue = true;
                var level = 0;
                while (_at < tokens.Count && !(level == 0 && (tokens[_at].Is(",") || tokens[_at].Is(";"))))
                {
                    var part = tokens[_at++];
                    isValue &= !(level == 0 && part is { Kind: VerilogAToken.Word, Value: "from" or "exclude" });
                    level += part.Is("(") || part.Is("[") || part.Is("{") ? 1 : part.Is(")") || part.Is("]") || part.Is("}") ? -1 : 0;
                    if (isValue && !(value.Count == 0 && part.Is("=")))
                    {
                        value.Add(part);
                    }
                }

                // Spice has one name for both cases, and the first one wins in ngspice.
                if (isThisList)
                {
                    lists.Add(token.Value);
                }
                else if (VerilogAModel.IsName(token.Value) && !parameters.Exists(p => p.Name.Equals(token.Value, StringComparison.OrdinalIgnoreCase)))
                {
                    var kind = type ?? (value is [{ Kind: VerilogAToken.Text }] ? VerilogAType.Text : VerilogAType.Real);
                    parameters.Add(new VerilogAParameter(token.Value, kind, Default(kind, value), description, unit, isInstance));
                }

                if (_at >= tokens.Count || tokens[_at++].Is(";"))
                {
                    return;
                }
            }
        }

        private static string? Default(VerilogAType type, List<Token> value)
        {
            if (type == VerilogAType.Text)
            {
                return value is [{ Kind: VerilogAToken.Text } text] ? text.Value : null;
            }

            var at = 0;
            return Sum(value, ref at, 0) is { } number && at == value.Count && double.IsFinite(number)
                ? (type == VerilogAType.Integer ? Math.Round(number, MidpointRounding.AwayFromZero) : number).ToString("R", CultureInfo.InvariantCulture)
                : null;
        }

        private static double? Sum(List<Token> value, ref int at, int depth)
        {
            var sum = Product(value, ref at, depth);
            while (at < value.Count && (value[at].Is("+") || value[at].Is("-")))
            {
                var sign = value[at++].Is("-") ? -1 : 1;
                sum += sign * Product(value, ref at, depth);
            }

            return sum;
        }

        private static double? Product(List<Token> value, ref int at, int depth)
        {
            var product = Factor(value, ref at, depth);
            while (at < value.Count && (value[at].Is("*") || value[at].Is("/")))
            {
                var divides = value[at++].Is("/");
                var factor = Factor(value, ref at, depth);
                product = divides ? product / factor : product * factor;
            }

            return product;
        }

        private static double? Factor(List<Token> value, ref int at, int depth)
        {
            if (at >= value.Count || depth > 50)
            {
                return null;
            }

            var token = value[at++];
            if (token.Is("-") || token.Is("+"))
            {
                return Factor(value, ref at, depth + 1) * (token.Is("-") ? -1 : 1);
            }

            if (token.Is("("))
            {
                var sum = Sum(value, ref at, depth + 1);
                return at < value.Count && value[at++].Is(")") ? sum : null;
            }

            return token.Kind == VerilogAToken.Number ? Number(token.Value) : null;
        }

        /// <summary>A number, which in Verilog-A has <c>M</c> for mega and <c>m</c> for milli.</summary>
        private static double? Number(string text)
        {
            var digits = text.Replace("_", "", StringComparison.Ordinal);
            var power = digits[^1] switch
            {
                'T' => 12, 'G' => 9, 'M' => 6, 'K' or 'k' => 3, 'm' => -3, 'u' => -6, 'n' => -9, 'p' => -12, 'f' => -15, 'a' => -18, _ => 0,
            };

            // As one number in the text, so that 0.1u is exactly what 1e-7 is.
            return double.TryParse(power == 0 ? digits : $"{digits[..^1]}e{power}", NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
        }
    }
}
