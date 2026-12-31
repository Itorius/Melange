using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Simulators.Ngspice;

/// <summary>A <c>.subckt</c>, <c>.model</c>, <c>.param</c> or <c>.func</c> of a netlist.</summary>
/// <param name="Name">The card and what it defines, in lower case: <c>.model 1n4148</c>.</param>
/// <param name="Text">Its lines.</param>
internal sealed record NgspiceBlock(string Name, string Text);

/// <summary>A model of LTspice's library, written for ngspice.</summary>
/// <param name="Blocks">What it defines, each with the name that nothing else in a netlist may have; empty when ngspice cannot simulate it.</param>
/// <param name="Problem">Why it cannot, to end the sentence "its model uses ...".</param>
/// <param name="Ignored">Parameters that have an effect in LTspice and none in ngspice.</param>
/// <param name="LeavesOutNoise">Whether it has noise that is not written.</param>
/// <param name="Needed">Parameters without a default, which a part has to give.</param>
internal sealed record NgspiceModel(ImmutableArray<NgspiceBlock> Blocks, string? Problem, ImmutableArray<string> Ignored, bool LeavesOutNoise, ImmutableArray<string> Needed);

/// <summary>
/// Writes a <c>.subckt</c> or <c>.model</c> of LTspice's library for ngspice: extra parameters of resistors, capacitors, inductors and
/// sources become parts of their own, and LTspice's idealized diodes, switches, amplifiers, gates and varistors become <c>B</c>
/// sources with the same curves. What cannot be written with the same behaviour is a problem; nothing is dropped silently.
/// </summary>
internal sealed partial class LTspiceModelText
{
    private const string Added = "melange_";
    private const string LeastSubthreshold = "0.03";

    /// <summary>What LTspice shows in its model picker, or uses for a part's rating.</summary>
    private static readonly HashSet<string> Ratings = new(StringComparer.OrdinalIgnoreCase)
    {
        "mfg", "type", "iave", "ipk", "irms", "vpk", "vceo", "icrating", "vds", "qg", "pwr", "tol", "vrms", "esr", "noiseless", "nojacob", "tripdv", "tripdt",
    };

    private static readonly HashSet<string> IdealDiode = ["ron", "roff", "vfwd", "vrev", "rrev", "ilimit", "revilimit", "epsilon", "revepsilon"];

    private static readonly HashSet<string> PlainMosfet = ["vto", "kp", "lambda", "ksubthres", "mtriode", "subthres", "rd", "rs", "rds", "cgs", "cgso", "is", "n", "pchan", "nchan", "ron"];

    private static readonly Dictionary<string, HashSet<string>> Known = new()
    {
        ["D"] = Set("is js rs n tt cjo cj0 cj vj pb m mj eg xti kf af fc bv ibv nbv nz isr nr ikf ik ikr tnom tref trs trs1 trs2 tbv1 tcv vp level area jsw cjsw cjp mjsw vjsw php ns"),
        ["VDMOS"] = Set("vto kp phi lambda theta rd rs rg rb rds tnom kf af mtriode subshift ksubthres tksubthres1 tksubthres2 vtotc bex texp0 texp1 trd1 trd2 trg1 trg2 trs1 trs2 trb1 trb2 bv ibv nbv n tt eg xti is vj cjo m fc cgdmin cgdmax a cgs rq vq pchan nchan vp"),
        ["BJT"] = Set("is ibe ibc bf nf vaf va ikf ik ise c2 ne br nr var vb ikr isc c4 nc rb irb rbm re rc cje vje pe mje me tf xtf vtf itf ptf cjc vjc pc mjc mc xcjc tr cjs csub ccs vjs ps mjs ms xtb eg xti fc kf af iss ns rco vo gamma qco nk nkf tnom tref level subs quasimod vg cn d tikf1 tikf2 tvaf1 tvaf2 trb1 trb2 trc1 trc2 tre1 tre2 trm1 trm2 tbf1 tbf2 tbr1 tbr2"),
        ["JFET"] = Set("vto vt0 beta lambda rd rs cgs cgd pb is n fc b tnom tcv vtotc bex betatce xti eg kf af nlev gdsnoi level"),
    };

    private readonly StringBuilder _text = new();
    private readonly List<NgspiceBlock> _blocks = [];
    private readonly SortedSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedSet<string> _needed = new(StringComparer.OrdinalIgnoreCase);
    private bool _leavesOutNoise;
    private int _derivatives;
    private bool _hasRandom;

    private LTspiceScope _scope = null!;
    private LTspiceExpression _expression = null!;
    private HashSet<(string Part, int Pin)> _measured = [];

    private LTspiceModelText()
    {
    }

    public static NgspiceModel Write(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var writer = new LTspiceModelText();
        try
        {
            writer.Write(LTspiceScope.Read(text));
            return writer._blocks.Exists(b => NgspiceSafety.Problem(b.Text) is not null)
                ? new NgspiceModel([], "commands that can start programs", [], false, [])
                : new NgspiceModel([.. writer._blocks], null, [.. writer._ignored], writer._leavesOutNoise || writer._hasRandom, [.. writer._needed]);
        }
        catch (UnsupportedModelException e)
        {
            return new NgspiceModel([], e.Message, [], false, []);
        }
    }

    private static HashSet<string> Set(string words) => [.. words.Split(' ')];

    private void Line(string line) => _text.Append(line).Append('\n');

    /// <summary>Makes the lines written so far a block.</summary>
    private void EndBlock()
    {
        if (_text.Length > 0)
        {
            var text = _text.ToString().TrimEnd('\n');
            _blocks.Add(new NgspiceBlock(BlockName().Match(text).Value.ToLowerInvariant(), text));
            _text.Clear();
        }
    }

    private void Write(LTspiceScope scope)
    {
        var (outer, expression, measured) = (_scope, _expression, _measured);
        _scope = scope;
        _measured = [];
        _expression = new LTspiceExpression
        {
            Own = scope.AllNames(),
            Node = Node,
            Derivative = Derivative,
            Random = () => _hasRandom = true,
            IsInSubcircuit = scope.Header is not null,
            Current = (part, pin) => part.StartsWith('V') || part.StartsWith('v') ? PartName(part) : Ammeter(part, pin),
        };

        // Which currents are asked for has to be known before the parts are written.
        foreach (var match in scope.Content.OfType<string>().Where(s => s[0] != '.' || LTspiceScope.Starts(s, ".func")).SelectMany(s => CurrentOf().Matches(s)))
        {
            var (kind, part) = (match.Groups["kind"].Value.ToUpperInvariant(), match.Groups["part"].Value);
            if (part[0] is not ('V' or 'v') && !_expression.Own.Contains(match.Value.Split('(')[0].Trim()))
            {
                _measured.Add((part.ToUpperInvariant(), kind is "G" or "B" ? 1 : kind is "S" or "E" ? 2 : 0));
            }
        }

        var header = scope.Header is null ? null : Header(scope.Header);
        var start = _text.Length;

        foreach (var item in scope.Content)
        {
            if (item is LTspiceScope inner)
            {
                Write(inner);
            }
            else
            {
                var statement = (string)item;
                if (statement[0] == '.')
                {
                    WriteCard(statement);
                }
                else
                {
                    WritePart(statement);
                }
            }

            if (scope.Parent is null)
            {
                EndBlock();
            }
        }

        if (header is not null)
        {
            // LTspice takes parameters that the header does not name; ngspice wants them there.
            var undefined = _expression.Undefined;
            if (undefined.Count > 0)
            {
                header += (header.Contains(" params:", StringComparison.Ordinal) ? "" : " params:") + string.Concat(undefined.Select(u => $" {u.Key}={u.Value ?? "0"}"));
                if (scope.Parent?.Parent is null)
                {
                    _needed.UnionWith(undefined.Where(u => u.Value is null).Select(u => u.Key));
                }
            }

            _text.Insert(start, header + "\n");
            Line(".ends");
        }

        (_scope, _expression, _measured) = (outer, expression, measured);
    }

    /// <summary>The current of a capacitor that has the voltage of the expression.</summary>
    private string Derivative(string of)
    {
        var name = $"{Added}ddt_{++_derivatives}";
        Line($"B{name} {name} 0 V={of}\nC{name} {name} {name}_i 1n\nV{name} {name}_i 0 0");
        return $"(1e9*I(V{name}))";
    }

    private string Header(string line)
    {
        var words = LTspiceScope.Words(line);
        var nodes = words.Skip(2).TakeWhile(w => !w.Contains('=', StringComparison.Ordinal) && !IsParams(w)).Select(Node).ToList();
        var parameters = words.Skip(2 + nodes.Count).Where(w => !IsParams(w)).Select(Assignment).ToList();
        if (words[1].Contains('.', StringComparison.Ordinal))
        {
            // ngspice does not find such a name when it has parameters, so one without them stands in front. Lines that give
            // parameters use the inner one.
            var inside = Added + Spelled(words[1]);
            Line($".subckt {words[1]} {string.Join(' ', nodes)}\nX1 {string.Join(' ', nodes)} {inside}\n.ends");
            words[1] = inside;
        }

        return string.Join(' ', [".subckt", words[1], .. nodes, .. parameters.Count == 0 ? [] : parameters.Prepend("params:")]);
    }

    private static bool IsParams(string word) => word.Equals("params:", StringComparison.OrdinalIgnoreCase) || word.Equals("param:", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>name=value</c> with the value written for ngspice.</summary>
    private string Assignment(string word) =>
        word.IndexOf('=', StringComparison.Ordinal) is > 0 and var equals ? $"{word[..equals]}={Value(word[(equals + 1)..])}" : throw new UnsupportedModelException($"'{word}'");

    /// <summary>A value: a number as it is, and an expression in braces.</summary>
    private string Value(string text) =>
        Plain().IsMatch(text) ? text : $"{{{_expression.Translate(Bare(text))}}}";

    private Term TermOf(string text) => Plain().IsMatch(text) ? Term.Parse(text) : new Term(null, $"({_expression.Translate(Bare(text))})");

    private static string Bare(string text)
    {
        text = text.Trim();
        return text.Length > 1 && (text[0], text[^1]) is ('{', '}') or ('\'', '\'') or ('"', '"') && text.IndexOf(text[0] == '{' ? '}' : text[0], 1) == text.Length - 1 ? text[1..^1] : text;
    }

    // ---- Cards ----

    private void WriteCard(string statement)
    {
        var card = statement.Split(' ', 2)[0].ToLowerInvariant();
        switch (card)
        {
            case ".model":
                WriteModel(LTspiceModel.Parse(statement) ?? throw new UnsupportedModelException("a .model that cannot be read"));
                break;
            case ".param" or ".params":
                foreach (var (name, value) in Assignments(statement[card.Length..]))
                {
                    Line($".param {name}={Value(value)}");
                }

                break;
            case ".func":
                var function = Function().Match(statement);
                if (!function.Success)
                {
                    throw new UnsupportedModelException("a .func that cannot be read");
                }

                var arguments = function.Groups["arguments"].Value;
                Line($".func {function.Groups["name"].Value}({arguments}) {{{_expression.Within(arguments.Split(',', StringSplitOptions.TrimEntries)).Translate(Bare(function.Groups["body"].Value))}}}");
                break;
            case ".ic" or ".nodeset":
                Line(VoltageOf().Replace(statement, m => $"V({Node(m.Groups[1].Value.Trim())})"));
                break;
            case ".backanno" or ".lib" or ".inc" or ".include" or ".save" or ".probe" or ".end":
                // Included files are part of the text already.
                break;
            default:
                throw new UnsupportedModelException($"LTspice's {card}");
        }
    }

    /// <summary>The assignments of a <c>.param</c> card, whose values can have spaces.</summary>
    private static IEnumerable<(string Name, string Value)> Assignments(string text)
    {
        var found = new List<(string Name, int Start, int ValueStart)>();
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            depth += text[i] is '(' or '{' ? 1 : text[i] is ')' or '}' ? -1 : 0;
            if (depth == 0 && LTspiceScope.Assigned().Match(text, i) is { Success: true } match && match.Index == i)
            {
                found.Add((match.Groups[1].Value, i, i + match.Length));
                i += match.Length - 1;
            }
        }

        return found.Select((f, n) => (f.Name, text[f.ValueStart..(n + 1 < found.Count ? found[n + 1].Start : text.Length)].Trim().TrimEnd(',')));
    }

    /// <summary>Whether this is a model for a part of its own, not one that a subcircuit uses.</summary>
    private bool IsAlone => _scope.Header is null && !_scope.Content.Exists(c => c is LTspiceScope);

    private void WriteModel(LTspiceModel model)
    {
        // Its parts are written as sources, which only those in the same text can be.
        if (IsIdeal(model) || model.Type == "VSWITCH" || (model.Type == "SW" && !IsHysteresis(model)))
        {
            if (IsAlone)
            {
                throw new UnsupportedModelException("LTspice's idealized " + (model.Type == "D" ? "diode" : "switch"));
            }

            return;
        }

        var known = model.Type switch
        {
            "D" => Known["D"],
            "VDMOS" => Known["VDMOS"],
            "NPN" or "PNP" => Known["BJT"],
            "NJF" or "PJF" => Known["JFET"],
            "NMOS" or "PMOS" or "SW" or "CSW" or "ISWITCH" or "RES" or "R" or "CAP" or "C" or "IND" or "L" or "LTRA" or "URC" => null,
            _ => throw new UnsupportedModelException($"a model of the type {model.Type}"),
        };
        var level = Resolved(model, "level") is { } given ? TermOf(given).Number : 1;
        if (model.Type is "NPN" or "PNP" ? level is not (1 or 2) : model.Type is "NMOS" or "PMOS" && level is not (1 or 2 or 3 or 8 or 14))
        {
            throw new UnsupportedModelException($"a transistor model of level {level?.ToString(CultureInfo.InvariantCulture) ?? "that is not a number"}");
        }

        var parameters = new List<string>();
        foreach (var (written, value) in model.Parameters)
        {
            // Two names for one parameter in LTspice.
            var name = model.Type == "VDMOS" && written == "cgso" ? "cgs" : written;

            // The rating of a power MOSFET, not a parameter of its curves.
            if (Ratings.Contains(name) || (model.Type == "VDMOS" && name == "ron"))
            {
                continue;
            }

            if (known?.Contains(name) == false)
            {
                _ignored.Add(name);
                continue;
            }

            parameters.Add(value is null ? name : $"{name}={Value(value)}");
        }

        if (model.Type == "VDMOS" && model.Like is null)
        {
            AddVdmosDefaults(parameters, IsAlone);
        }

        Line($".model {_scope.NameOf(model)} {(model.Like is null ? "" : $"ako:{model.Like} ")}{model.Type}({string.Join(' ', parameters)})");
    }

    /// <summary>
    /// What ngspice assumes for a power MOSFET is not what LTspice does: LTspice has no capacitance and no subthreshold current that the
    /// model does not name. ngspice needs a little of the latter: below 0.03 it finds no solution for many of the standard models.
    /// Those inside a subcircuit carry less current, so that much would be wrong, and a tenth of it is enough.
    /// </summary>
    private static void AddVdmosDefaults(List<string> parameters, bool isPart)
    {
        foreach (var name in new[] { "cgs", "cgdmin", "cgdmax", "cjo" }.Where(n => !parameters.Exists(p => p.StartsWith(n + "=", StringComparison.Ordinal))))
        {
            parameters.Add(name + "=0");
        }

        const string Subthreshold = "ksubthres=";
        var at = parameters.FindLastIndex(p => p.StartsWith(Subthreshold, StringComparison.Ordinal));
        if (at < 0)
        {
            parameters.Add(Subthreshold + (isPart ? LeastSubthreshold : "0.003"));
        }
        else if (isPart && Term.Parse(parameters[at][Subthreshold.Length..]).Number < 0.03)
        {
            parameters[at] = Subthreshold + LeastSubthreshold;
        }
    }

    /// <summary>A parameter of a model, or of the one it is a variant of.</summary>
    private string? Resolved(LTspiceModel model, string parameter) =>
        model[parameter] ?? (model.Like is { } like && _scope.FindModel(like) is { } other && other != model ? Resolved(other, parameter) : null);

    private static bool IsIdeal(LTspiceModel model) => model.Type == "D" && model.Parameters.Any(p => IdealDiode.Contains(p.Name));

    /// <summary>Whether a switch is one ngspice has: with a hysteresis, or none.</summary>
    private bool IsHysteresis(LTspiceModel model) =>
        model.Like is null && model.Parameters.All(p => p.Name is "vt" or "vh" or "ron" or "roff" || Ratings.Contains(p.Name)) && (model["vh"] is not { } vh || TermOf(vh).Number >= 0);

    // ---- Parts ----

    private void WritePart(string statement)
    {
        var words = LTspiceScope.Words(statement);
        var (name, letter) = (PartName(words[0]), char.ToUpperInvariant(words[0][0]));
        switch (letter)
        {
            case 'R':
                WriteResistor(name, words);
                break;
            case 'C':
                WriteCapacitor(name, words);
                break;
            case 'L':
                WriteInductor(name, words);
                break;
            case 'V' or 'I':
                WriteSource(name, letter, words);
                break;
            case 'B':
                WriteBehavioural(name, words, 2);
                break;
            case 'E' or 'G':
                WriteControlled(name, letter, words);
                break;
            case 'F' or 'H':
                Line($"{name} {string.Join(' ', Nodes(words, 2))} {string.Join(' ', words.Skip(3).Select(ControlledWord))}");
                break;
            case 'S':
                WriteSwitch(name, words);
                break;
            case 'D':
                WriteDiode(name, words);
                break;
            case 'Q' or 'M' or 'J' or 'Z':
                WriteTransistor(name, letter, words);
                break;
            case 'W':
                Line($"{name} {string.Join(' ', Nodes(words, 2))} {string.Join(' ', words.Skip(3))}");
                break;
            case 'T' or 'O':
                Line($"{name} {string.Join(' ', Nodes(words, 4))} {string.Join(' ', words.Skip(5).Select(w => w.Contains('=', StringComparison.Ordinal) ? Assignment(w) : w))}");
                break;
            case 'K':
                // ngspice couples two at a time.
                var coupled = words.Skip(1).Take(words.Count - 2).Select(PartName).ToList();
                for (var i = 0; i < coupled.Count; i++)
                {
                    for (var j = i + 1; j < coupled.Count; j++)
                    {
                        Line($"{name}{(coupled.Count == 2 ? "" : $"_{i}_{j}")} {coupled[i]} {coupled[j]} {Value(words[^1])}");
                    }
                }

                break;
            case 'X':
                WriteSubcircuit(name, words);
                break;
            case 'A':
                WriteSpecialFunction(name, words);
                break;
            default:
                throw new UnsupportedModelException($"LTspice's part {words[0]}");
        }
    }

    /// <summary>The nodes of a part, with a source in front of the pins whose current the model asks for.</summary>
    private List<string> Nodes(List<string> words, int count)
    {
        if (words.Count <= count)
        {
            throw new UnsupportedModelException($"the part {words[0]}, which is not complete");
        }

        var nodes = words.Skip(1).Take(count).Select(Node).ToList();
        for (var pin = 0; pin < count; pin++)
        {
            if (_measured.Contains((words[0].ToUpperInvariant(), pin)))
            {
                var ammeter = Ammeter(words[0], pin);
                Line($"{ammeter} {nodes[pin]} {ammeter}_n 0");
                nodes[pin] = ammeter + "_n";
            }
        }

        return nodes;
    }

    private static string Ammeter(string part, int pin) => $"V{Added}i{pin}_{PartName(part)}";

    /// <summary>The parameters after the nodes and the value, checked against those that can be written; ratings are left out.</summary>
    private static Dictionary<string, string> Extras(List<string> words, IEnumerable<string> rest, params string[] known)
    {
        var extras = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var word in rest)
        {
            var equals = word.IndexOf('=', StringComparison.Ordinal);
            var (name, value) = equals > 0 ? (word[..equals], word[(equals + 1)..]) : (word, "");
            if (known.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                extras[name] = value;
            }
            else if (!Ratings.Contains(name))
            {
                throw new UnsupportedModelException($"'{name}' for the part {words[0]}");
            }
        }

        return extras;
    }

    /// <summary>Drops what follows a noise parameter up to the next parameter: formulas of the frequency are often written with spaces.</summary>
    private static IEnumerable<string> WithoutSpacedNoise(IEnumerable<string> words)
    {
        var isInNoise = false;
        foreach (var word in words)
        {
            var isParameter = Parameter().IsMatch(word) || word.ToUpperInvariant() is "LINEAR" or "ASYM";
            isInNoise = isParameter ? NoiseParameter().IsMatch(word) : isInNoise;
            if (isParameter || !isInNoise)
            {
                yield return word;
            }
        }
    }

    [GeneratedRegex(@"^[a-z_]\w*=(?!=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    [GeneratedRegex(@"^(en|in|incm)k?=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoiseParameter();

    private bool IsGiven(Dictionary<string, string> extras, string name) => extras.TryGetValue(name, out var value) && !TermOf(value).IsZero;

    private string Given(Dictionary<string, string> extras, params string[] names) =>
        string.Concat(names.Where(extras.ContainsKey).Select(e => $" {e}={Value(extras[e])}"));

    private void WriteResistor(string name, List<string> words)
    {
        var nodes = Nodes(words, 2);
        List<string> line = [name, .. nodes];
        for (var i = 3; i < words.Count; i++)
        {
            var word = words[i];
            if (word.StartsWith("r=", StringComparison.OrdinalIgnoreCase))
            {
                line.Add($"r={Value(word[2..])}");
            }
            else if (word.Equals("noiseless", StringComparison.OrdinalIgnoreCase))
            {
                line.Add("noisy=0");
            }
            else if (word.StartsWith("tc=", StringComparison.OrdinalIgnoreCase))
            {
                // Up to six coefficients, also with spaces between them; ngspice knows two.
                var coefficients = word[3..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
                while (i + 1 < words.Count && Plain().IsMatch(words[i + 1]))
                {
                    coefficients.Add(words[++i]);
                }

                line.AddRange(coefficients.Take(2).Select((c, n) => $"tc{n + 1}={Value(c)}"));
                if (coefficients.Skip(2).Any(c => !TermOf(c).IsZero))
                {
                    _ignored.Add("tc3");
                }
            }
            else if (word.Contains('=', StringComparison.Ordinal))
            {
                line.AddRange(Extras(words, [word], "tc1", "tc2", "temp", "m").Select(e => $"{e.Key}={Value(e.Value)}"));
            }
            else
            {
                line.Add(_scope.FindModel(word) is null ? Value(word) : word);
            }
        }

        Line(string.Join(' ', line));
    }

    private void WriteCapacitor(string name, List<string> words)
    {
        var nodes = Nodes(words, 2);
        var extras = Extras(words, words.Skip(4), "rser", "lser", "rpar", "cpar", "ic", "m", "tc", "temp");
        var (first, second) = (nodes[0], nodes[1]);
        if (IsGiven(extras, "rpar"))
        {
            Line($"R{Added}rpar_{name} {first} {second} {Value(extras["rpar"])} noisy=0");
        }

        if (IsGiven(extras, "cpar"))
        {
            Line($"C{Added}cpar_{name} {first} {second} {Value(extras["cpar"])}");
        }

        first = InSeries(name, first, extras);
        var value = words[3];
        if (value.StartsWith("q=", StringComparison.OrdinalIgnoreCase))
        {
            // x is the voltage across the capacitor.
            value = $"q={{{ChargeVoltage().Replace(_expression.Translate(Bare(value[2..])), $"V({first},{second})")}}}";
        }
        else
        {
            value = Value(value);
        }

        var line = $"{name} {first} {second} {value}";
        if (extras.TryGetValue("tc", out var coefficients))
        {
            line += string.Concat(coefficients.Split(',', StringSplitOptions.TrimEntries).Take(2).Select((c, i) => $" tc{i + 1}={Value(c)}"));
        }

        Line(line + Given(extras, "ic", "m", "temp"));
        if (extras.TryGetValue("ic", out var initial))
        {
            // LTspice holds it while it looks for the operating point; ngspice can for a voltage to ground.
            if (second == "0")
            {
                Line($".ic V({first})={Value(initial)}");
            }
            else if (first == "0")
            {
                Line($".ic V({second})={{-({TermOf(initial)})}}");
            }
            else
            {
                _ignored.Add("ic");
            }
        }
    }

    /// <summary>Puts the series resistance and inductance of a part in front of it, and gives the node after them.</summary>
    private string InSeries(string name, string node, Dictionary<string, string> extras)
    {
        foreach (var (extra, letter, end) in new[] { ("rser", 'R', " noisy=0"), ("lser", 'L', "") })
        {
            if (IsGiven(extras, extra))
            {
                var next = $"{Added}{extra}_{name}";
                Line($"{letter}{Added}{extra}_{name} {node} {next} {Value(extras[extra])}{end}");
                node = next;
            }
        }

        return node;
    }

    private void WriteInductor(string name, List<string> words)
    {
        var nodes = Nodes(words, 2);
        if (words.Count < 4 || words[3].Contains('=', StringComparison.Ordinal))
        {
            throw new UnsupportedModelException($"a nonlinear inductor ({words[0]})");
        }

        var extras = Extras(words, words.Skip(4), "rser", "rpar", "cpar", "ic", "m", "temp");
        if (IsGiven(extras, "rpar"))
        {
            Line($"R{Added}rpar_{name} {nodes[0]} {nodes[1]} {Value(extras["rpar"])} noisy=0");
        }

        if (IsGiven(extras, "cpar"))
        {
            Line($"C{Added}cpar_{name} {nodes[0]} {nodes[1]} {Value(extras["cpar"])}");
        }

        // After the inductor, so that a coupling keeps its first end.
        var end = nodes[1];
        if (IsGiven(extras, "rser"))
        {
            end = $"{Added}rser_{name}";
            Line($"R{Added}rser_{name} {end} {nodes[1]} {Value(extras["rser"])} noisy=0");
        }

        Line($"{name} {nodes[0]} {end} {Value(words[3])}" + Given(extras, "ic", "m", "temp"));
    }

    private void WriteSource(string name, char letter, List<string> words)
    {
        var nodes = Nodes(words, 2);
        var rest = words.Skip(3).ToList();
        var extras = Extras(words, rest.Where(w => IsOneOf(w, "rser", "cpar", "load", "rpar")), "rser", "cpar", "load", "rpar");
        rest.RemoveAll(w => extras.Keys.Any(e => IsOneOf(w, e)));
        if (rest.Exists(w => w.Contains("file=", StringComparison.OrdinalIgnoreCase) || w.Contains("repeat", StringComparison.OrdinalIgnoreCase) || w.StartsWith("tbl", StringComparison.OrdinalIgnoreCase)
            || w.StartsWith("r=", StringComparison.OrdinalIgnoreCase) || w.StartsWith("step", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnsupportedModelException($"the kind of source {words[0]} is");
        }

        if (IsGiven(extras, "rpar"))
        {
            Line($"R{Added}rpar_{name} {nodes[0]} {nodes[1]} {Value(extras["rpar"])} noisy=0");
        }

        if (extras.ContainsKey("load"))
        {
            // A load takes no current at 0 V: a parabola up to 0.5 V, and a resistance below 0 V.
            if (letter != 'I' || rest.Count != 1)
            {
                throw new UnsupportedModelException($"the load {words[0]}");
            }

            var v = Voltage(nodes[0], nodes[1]);
            var least = $"max(min({v},0.5),0)";
            Line($"B{Added}{name} {nodes[0]} {nodes[1]} I={TermOf(rest[0])}*(4*{least}*(1-{least})+4*min({v},0))");
            return;
        }

        if (IsGiven(extras, "cpar"))
        {
            Line($"C{Added}cpar_{name} {nodes[0]} {nodes[1]} {Value(extras["cpar"])}");
        }

        nodes[0] = InSeries(name, nodes[0], extras);
        if (rest.Count == 1 && rest[0].StartsWith('{') && TermOf(rest[0]) is var term && term.ToString().Contains("temper", StringComparison.Ordinal))
        {
            // Only behavioural sources know the temperature. The current of a voltage source stays that of the part with its name.
            if (letter == 'I')
            {
                Line($"B{Added}{name} {nodes[0]} {nodes[1]} I={term}");
            }
            else
            {
                Line($"{name} {nodes[0]} {Added}{name}_warm 0\nB{Added}{name} {Added}{name}_warm {nodes[1]} V={term}");
            }

            return;
        }

        Line($"{name} {nodes[0]} {nodes[1]} {string.Join(' ', rest.Select(SourceWord))}");
    }

    private static bool IsOneOf(string word, params string[] names) => names.Contains(word.Split('=')[0], StringComparer.OrdinalIgnoreCase);

    /// <summary>A word of a source's value: a number, an expression in braces, or a waveform with its arguments.</summary>
    private string SourceWord(string word) => Braces().Replace(word, m => $"{{{_expression.Translate(m.Value[1..^1])}}}");

    private string ControlledWord(string word) =>
        word.StartsWith('{') ? Value(word)
        : word[0] is 'V' or 'v' ? PartName(word)
        : word.StartsWith("poly", StringComparison.OrdinalIgnoreCase) || Plain().IsMatch(word) ? word
        : throw new UnsupportedModelException($"'{word}'");

    private void WriteBehavioural(string name, List<string> words, int count)
    {
        var nodes = Nodes(words, count);
        var rest = string.Join(' ', words.Skip(1 + count));
        if (BehaviouralValue().Match(rest) is not { Success: true } value)
        {
            throw new UnsupportedModelException($"the kind of source {words[0]} is");
        }

        WriteBehavioural(name, words, nodes, char.ToUpperInvariant(value.Groups["kind"].Value[0]), _expression.Translate(value.Groups["value"].Value), LTspiceScope.Words(value.Groups["extras"].Value));
    }

    private void WriteBehavioural(string name, List<string> words, List<string> nodes, char kind, string value, IEnumerable<string> rest)
    {
        var extras = Extras(words, rest, "rpar", "cpar", "rser");
        var isCurrent = kind == 'I';
        foreach (var (extra, letter, end) in new[] { ("rpar", 'R', " noisy=0"), ("cpar", 'C', "") })
        {
            if (IsGiven(extras, extra))
            {
                Line($"{letter}{Added}{extra}_{name} {nodes[0]} {nodes[1]} {Value(extras[extra])}{end}");
            }
        }

        if (!isCurrent)
        {
            nodes = [InSeries(name, nodes[0], extras), nodes[1]];
        }

        Line($"{(name[0] is 'B' or 'b' ? name : $"B{Added}{name}")} {nodes[0]} {nodes[1]} {kind}={value}");
    }

    private void WriteControlled(string name, char letter, List<string> words)
    {
        // Each pair of nodes can be in brackets.
        foreach (var at in new[] { 1, 3 })
        {
            if (words.Count > at && NodePair().Match(words[at]) is { Success: true } pair)
            {
                words = [.. words[..at], pair.Groups[1].Value, pair.Groups[2].Value, .. words[(at + 1)..]];
            }
        }

        var nodes = Nodes(words, 2);
        var kind = letter == 'E' ? 'V' : 'I';
        var rest = string.Join(' ', words.Skip(3));
        if (rest.StartsWith("value", StringComparison.OrdinalIgnoreCase) && !char.IsLetterOrDigit(rest.ElementAtOrDefault(5)))
        {
            var value = LTspiceScope.Words(rest[5..].TrimStart('=', ' '));
            WriteBehavioural(name, words, nodes, kind, _expression.Translate(value[0]), value.Skip(1));
        }
        else if (OwnTable().Match(rest) is { Success: true } table)
        {
            // TABLE {expression} = (x,y) (x,y)
            WriteBehavioural(name, words, nodes, kind, _expression.Table(Bare(table.Groups["x"].Value), Points(table.Groups["points"].Value)), []);
        }
        else if (rest.StartsWith("poly", StringComparison.OrdinalIgnoreCase))
        {
            // Nodes and numbers.
            var parts = rest[(rest.IndexOf(')', StringComparison.Ordinal) + 1)..];
            var count = int.TryParse(PolyCount().Match(rest).Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 1;
            var terms = parts.Split([' ', '(', ')', ','], StringSplitOptions.RemoveEmptyEntries);
            Line($"{name} {string.Join(' ', nodes)} poly({count}) {string.Join(' ', terms.Select((t, i) => i < 2 * count ? Node(t) : Value(t)))}");
        }
        else
        {
            var by = words.Skip(3).Take(2).Select(Node).ToList();
            var after = words.Skip(5).ToList();
            if (after.Count == 0 || words[3].Contains('=', StringComparison.Ordinal) || words[3].Contains('{', StringComparison.Ordinal))
            {
                throw new UnsupportedModelException($"the kind of source {words[0]} is");
            }

            var v = Voltage(by[0], by[1]);
            if (after[0].StartsWith("table", StringComparison.OrdinalIgnoreCase))
            {
                var points = string.Join(' ', after)["table".Length..].TrimStart('=', ' ');
                WriteBehavioural(name, words, nodes, kind, _expression.Table(v, Points(points)), []);
                return;
            }

            if (after[0].Contains('=', StringComparison.Ordinal))
            {
                throw new UnsupportedModelException($"'{after[0].Split('=')[0]}' for the part {words[0]}");
            }

            var gain = after[0];
            var extras = Extras(words, after.Skip(1), "vto", "dir", "rpar", "cpar", "rser", "m");
            var more = after.Skip(1).Where(w => IsOneOf(w, "rpar", "cpar", "rser")).ToList();
            if (extras.TryGetValue("m", out var parallel))
            {
                gain = $"{{({Bare(gain)})*({Bare(parallel)})}}";
            }

            if (extras.TryGetValue("dir", out var direction) && TermOf(direction) is var dir && !dir.IsZero)
            {
                if (letter != 'G' || dir.Number is not { } way)
                {
                    throw new UnsupportedModelException($"'dir' for the part {words[0]}");
                }

                // One-way: the square of what is above the threshold.
                var threshold = extras.TryGetValue("vto", out var vto) ? TermOf(vto) : 0;
                var above = way > 0 ? $"max({new Term(null, v) - threshold},0)" : $"max({threshold - new Term(null, v)},0)";
                WriteBehavioural(name, words, nodes, kind, $"{(way > 0 ? "" : "-")}{TermOf(gain)}*{above}*{above}", more);
            }
            else if (more.Count > 0)
            {
                WriteBehavioural(name, words, nodes, kind, $"{TermOf(gain)}*{v}", more);
            }
            else
            {
                Line($"{name} {string.Join(' ', nodes)} {string.Join(' ', by)} {Value(gain)}");
            }
        }
    }

    /// <summary>The numbers of <c>(x,y) (x,y)</c> or <c>(x y, x y)</c>, in order.</summary>
    private static List<string> Points(string text)
    {
        var points = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            if (depth == 0 && c is ' ' or ',' or '(' or ')')
            {
                if (i > start)
                {
                    points.Add(text[start..i]);
                }

                start = i + 1;
            }

            depth += c == '{' ? 1 : c == '}' ? -1 : 0;
        }

        return points.Count > 1 && points.Count % 2 == 0 ? points : throw new UnsupportedModelException("a table that cannot be read");
    }

    private static string Voltage(string plus, string minus) => minus == "0" ? $"V({plus})" : $"V({plus},{minus})";

    private void WriteSwitch(string name, List<string> words)
    {
        // The nodes may also be written in pairs, as (a,b).
        words = [words[0], .. words.Skip(1).SelectMany(w => w.StartsWith('(') || w.EndsWith(')') ? w.Split(['(', ',', ')'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [w])];
        var nodes = Nodes(words, 4);
        var model = words.Count > 5 ? _scope.FindModel(words[5], 'S') : null;
        if (model is null)
        {
            throw new UnsupportedModelException($"the switch {words[0]} without its model");
        }

        var isPSpice = model.Type == "VSWITCH";
        if (!isPSpice && (model.Type is not "SW" || IsHysteresis(model)))
        {
            Line($"{name} {string.Join(' ', nodes)} {string.Join(' ', words.Skip(5))}");
            return;
        }

        if (words.Count > 6 || model.Like is not null)
        {
            throw new UnsupportedModelException($"the kind of switch {words[0]} is");
        }

        if (model.Parameters.FirstOrDefault(p => p.Name is not ("vt" or "vh" or "von" or "voff" or "ron" or "roff" or "level" or "vser" or "lser" or "ilimit" or "epsilon" or "oneway") && !Ratings.Contains(p.Name)) is { Name: { } other })
        {
            throw new UnsupportedModelException($"'{other}' of the switch {words[0]}");
        }

        Term Get(string parameter, double otherwise) => model[parameter] is { } given ? TermOf(given) : otherwise;
        Term? Maybe(string parameter) => model[parameter] is { } given && TermOf(given) is { IsZero: false } value ? value : null;
        var (ron, roff, vt, vh) = (Get("ron", 1), Get("roff", 1 / LTspiceFormula.Gmin), Get("vt", 0), Get("vh", 0));
        if (isPSpice)
        {
            // PSpice's switch has the smooth curve between two voltages, in either order.
            roff = Get("roff", 1e6);
            vt = (Get("von", 1) + Get("voff", 0)) / 2;
            vh = (Get("voff", 0) - Get("von", 1)) / 2;
        }

        var (limit, vser) = (Maybe("ilimit"), Get("vser", 0));
        var on = Term.Call("ln", Math.Log, ron);
        var off = Term.Call("ln", Math.Log, roff);
        var x = new Term(null, Voltage(nodes[2], nodes[3])) - vt;
        if (IsGiven(new Dictionary<string, string> { ["lser"] = model["lser"] ?? "0" }, "lser"))
        {
            var next = $"{Added}lser_{name}";
            Line($"L{Added}lser_{name} {nodes[0]} {next} {Value(model["lser"]!)}");
            nodes[0] = next;
        }

        var v = new Term(null, Voltage(nodes[0], nodes[1]));
        Term current;
        if (Get("level", 1).Number == 2)
        {
            if (vh.IsZero || (vh.Number is null))
            {
                throw new UnsupportedModelException($"the kind of switch {words[0]} is");
            }

            // The logarithm of the conductance goes from off to on as an arctangent.
            var g = new Term(null, $"exp({(off - on) / Math.PI * new Term(null, $"atan({x / Math.Abs(vh.Number.Value)})") - ((on + off) / 2)})");
            // One-way: from the second node to the first, up to 10 A if it does not say.
            var epsilon = Maybe("epsilon");
            var isOneWay = model.Has("oneway");
            current = vser.IsZero && epsilon is null && !isOneWay
                ? limit is { } most ? most * new Term(null, $"tanh({g * v / most})") : g * v
                : new Term(null, $"({v * LTspiceFormula.Gmin}-{LTspiceFormula.Conducts(new Term(null, $"(-{v}-{vser})"), g, epsilon, limit ?? (isOneWay ? 10 : null))})");
        }
        else
        {
            if (model.Has("oneway"))
            {
                throw new UnsupportedModelException($"'oneway' of the switch {words[0]}");
            }

            // Without a hysteresis it is on or off. With a negative one it goes smoothly from off to on, as a cubic of the logarithm.
            Term g;
            if (vh.Number is not { } width)
            {
                throw new UnsupportedModelException($"the kind of switch {words[0]} is");
            }

            if (width > 0 && !isPSpice)
            {
                var state = $"{Added}state_{name}";
                WriteComparator(state, nodes[2], nodes[3], vt, width, 1e-9);
                g = new Term(null, $"(V({state})>0.5?{(Term)1 / ron}:{(Term)1 / roff})");
            }
            else if (width == 0)
            {
                g = new Term(null, $"({x}>0?{(Term)1 / ron}:{(Term)1 / roff})");
            }
            else
            {
                var t = $"max(min({x / -width},1),-1)";
                g = new Term(null, $"exp({(off - on) / 4}*(3*{t}-{t}*{t}*{t})-{(on + off) / 2})");
            }

            // With a voltage of its own, a smooth switch conducts one way.
            var u = v + vser;
            current = width != 0 && !vser.IsZero ? new Term(null, $"({u}<0?{g}:{(Term)1 / roff})") * u : g * u;
            if (limit is { } most)
            {
                current = new Term(null, $"max(min({current},{most}),{(Term)0 - most})");
            }
        }

        Line($"B{Added}{name} {nodes[0]} {nodes[1]} I={current}");
    }

    private void WriteDiode(string name, List<string> words)
    {
        var nodes = Nodes(words, 2);
        var model = words.Count > 3 ? _scope.FindModel(words[3], 'D') : null;
        if (model is null || !IsIdeal(model))
        {
            var extras = Extras(words, words.Skip(4).Where(w => w.Contains('=', StringComparison.Ordinal)), "m", "temp", "area", "ic");
            var line = $"{name} {string.Join(' ', nodes)} {(model is null ? words.ElementAtOrDefault(3) ?? "D" : _scope.NameOf(model))}{string.Concat(words.Skip(4).Where(w => !w.Contains('=', StringComparison.Ordinal)).Select(w => " " + Value(w)))}";
            Line(line + string.Concat(extras.Select(e => $" {e.Key}={Value(e.Value)}")));
            return;
        }

        if (model.Like is not null || model.Parameters.FirstOrDefault(p => !IdealDiode.Contains(p.Name) && !Ratings.Contains(p.Name) && p.Name is not ("kf" or "af" or "cjo" or "cj0")) is { Name: not null })
        {
            throw new UnsupportedModelException($"an ideal diode with other parameters ({words[0]})");
        }

        var given = Extras(words, words.Skip(4), "m", "n", "area", "temp");
        Term Get(string parameter, Term otherwise) => model[parameter] is { } text ? TermOf(text) : otherwise;
        Term? Maybe(string parameter) => model[parameter] is { } text && TermOf(text) is { IsZero: false } value ? value : null;
        Term Factor(string parameter) => given.TryGetValue(parameter, out var text) ? TermOf(text) : 1;
        var count = Factor("m") * Factor("area");
        var v = new Term(null, Voltage(nodes[0], nodes[1])) / Factor("n");
        var ron = Get("ron", 1);
        var off = (Term)1 / Get("roff", 1 / LTspiceFormula.Gmin);

        // The resistance when it is off goes on in parallel, so that the slope above the threshold is that of Ron. On a side with a
        // limit its current stays what it is at the threshold.
        var forward = Get("vfwd", 0);
        Term? reverse = model["vrev"] is null ? null : Get("vrev", 0);
        var (most, least) = (Maybe("ilimit"), reverse is null ? null : Maybe("revilimit"));
        var below = most is null ? v : new Term(null, $"min({v},{forward})");
        below = least is null ? below : new Term(null, $"max({below},{(Term)0 - reverse!.Value})");
        Term Side(Term u, Term resistance, Term? epsilon, Term? limit) => limit is null
            ? LTspiceFormula.Conducts(u, ((Term)1 / resistance) - off, epsilon, null)
            : LTspiceFormula.Conducts(u, (Term)1 / resistance, epsilon, limit, off);
        var current = (below * off) + Side(v - forward, ron, Maybe("epsilon"), most);
        if (reverse is { } back)
        {
            current -= Side(new Term(null, $"(-{v})") - back, Get("rrev", ron), Maybe("revepsilon"), least);
        }

        Line($"B{Added}{name} {nodes[0]} {nodes[1]} I={count * current}");
        if ((Maybe("cjo") ?? Maybe("cj0")) is { } capacitance)
        {
            Line($"C{Added}{name} {nodes[0]} {nodes[1]} {{{count * capacitance / Factor("n")}}}");
        }
    }

    /// <summary>
    /// Whether a power MOSFET has no capacitance that depends on its voltages, as those that LTspice's models of amplifiers and
    /// regulators are made of.
    /// </summary>
    private bool IsPlainMosfet(LTspiceModel model) =>
        model.Type == "VDMOS" && model.Like is null && !IsAlone
        && model.Parameters.All(p => PlainMosfet.Contains(p.Name) || Ratings.Contains(p.Name) || (p.Value is { } value && TermOf(value).IsZero));

    /// <summary>
    /// Such a MOSFET as a source. ngspice's own one has a body diode also when it should have none, leaves out lambda when the current
    /// flows backwards, and finds no solution without capacitances when it has as little subthreshold current as here.
    /// </summary>
    private void WritePlainMosfet(string name, List<string> nodes, LTspiceModel model, Term count, Term? temperature)
    {
        _leavesOutNoise = true;
        var isP = model.Has("pchan");
        var (drain, gate, source) = (nodes[0], nodes[1], nodes[2]);
        Term Get(string parameter, Term otherwise) => model[parameter] is { } text ? TermOf(text) : otherwise;
        string Between(string a, string b) => isP ? Voltage(b, a) : Voltage(a, b);

        foreach (var (parameter, pin) in new[] { ("rd", 0), ("rs", 2) })
        {
            if (Get(parameter, 0) is { IsZero: false } resistance)
            {
                var inner = $"{Added}{name}_{parameter}";
                Line($"R{inner} {nodes[pin]} {inner} {{{resistance / count}}}");
                (drain, source) = pin == 0 ? (inner, source) : (drain, inner);
            }
        }

        if (Get("rds", 0) is { IsZero: false } shunt)
        {
            Line($"R{Added}{name}_rds {nodes[0]} {nodes[2]} {{{shunt / count}}}");
        }

        if (Get("cgs", Get("cgso", 0)) is { IsZero: false } capacitance)
        {
            Line($"C{Added}{name} {gate} {source} {{{capacitance * count}}}");
        }

        // The end with the lower voltage is the source, so the higher of the two gate voltages counts.
        var v = Between(drain, source);
        var threshold = isP ? (Term)0 - Get("vto", 0) : Get("vto", 0);
        var soft = Get("ksubthres", model["subthres"] is null ? 1e-3 : SubthresholdOf(Get("subthres", 0) / Get("kp", 1)));
        soft = soft.IsZero ? 1e-3 : soft;
        var u = (new Term(null, $"max({Between(gate, source)},{Between(gate, drain)})") - threshold) / soft;
        var above = soft * new Term(null, $"(max({u},0)+ln(1+exp(-abs({u}))))");
        var part = $"max(min({Get("mtriode", 1) * new Term(null, v)},{above}),-{above})";
        var gain = count * Get("kp", 1) * ((Term)1 + (Get("lambda", 0) * new Term(null, $"abs({v})")));
        var mobility = temperature?.Number == 27 ? "" : $"*exp(-1.5*ln(({temperature?.Text ?? "temper"}+273.15)/300.15))";
        var (plus, minus) = isP ? (source, drain) : (drain, source);
        Line($"B{Added}{name} {plus} {minus} I={LTspiceFormula.Gmin.ToString("R", CultureInfo.InvariantCulture)}*{v}+{gain}*{part}*({above}-abs({part})/2){mobility}");
        var saturation = Get("is", 1e-14);
        if (!saturation.IsZero)
        {
            var diode = $"{Added}body_{name}";
            Line($"D{Added}{name} {minus} {plus} {diode}{(temperature is { } own ? $" temp={{{own}}}" : "")}\n.model {diode} D(is={{{count * saturation}}} n={{{Get("n", 1)}}})");
        }
    }

    /// <summary>The ksubthres with the same curve as a subthres, by its ratio to kp; fitted to LTspice 26.2.1.</summary>
    private static Term SubthresholdOf(Term ratio)
    {
        static double Of(double ratio) => Math.Max(0.0272207, (Math.Sqrt(1 + (4 * Math.Sqrt(2 * ratio))) - 1) / 2);
        return ratio.Number is { } number ? Of(number) : new Term(null, $"max(0.0272207,(sqrt(1+4*sqrt(2*{ratio}))-1)/2)");
    }

    private void WriteTransistor(string name, char letter, List<string> words)
    {
        // The nodes end where the model is.
        var at = words.FindIndex(Math.Min(4, words.Count), w => _scope.FindModel(w) is not null);
        var count = at > 0 ? at - 1 : letter == 'M' ? 4 : 3;
        if (words.Count <= count + 1)
        {
            throw new UnsupportedModelException($"the part {words[0]}, which is not complete");
        }

        var nodes = Nodes(words, count);
        var model = _scope.FindModel(words[count + 1], letter == 'Z' ? 'J' : letter);
        if (model is not null && IsPlainMosfet(model))
        {
            string? Own(string start) => words.Skip(count + 2).LastOrDefault(w => w.StartsWith(start, StringComparison.OrdinalIgnoreCase))?[start.Length..];
            if (words.Skip(count + 2).All(w => w.Split('=')[0].ToUpperInvariant() is "M" or "TEMP" || Ratings.Contains(w.Split('=')[0])))
            {
                WritePlainMosfet(name, nodes, model, Own("m=") is { } m ? TermOf(m) : 1, Own("temp=") is { } temperature ? TermOf(temperature) : null);
                return;
            }
        }

        var rest = words.Skip(count + 2).Where(w => !Ratings.Contains(w)).Select(w => w.Contains('=', StringComparison.Ordinal) ? Assignment(w) : w.Equals("off", StringComparison.OrdinalIgnoreCase) ? w : Value(w));
        Line(string.Join(' ', [name, .. nodes, model is null ? words[count + 1] : _scope.NameOf(model), .. rest]));
    }

    private void WriteSubcircuit(string name, List<string> words)
    {
        var plain = words.Skip(1).TakeWhile(w => !w.Contains('=', StringComparison.Ordinal) && !IsParams(w)).ToList();
        if (plain.Count < 2)
        {
            throw new UnsupportedModelException($"the part {words[0]}, which is not complete");
        }

        var nodes = Nodes(words, plain.Count - 1);
        if (plain[^1].Contains('{', StringComparison.Ordinal))
        {
            throw new UnsupportedModelException("a subcircuit whose name is worked out");
        }

        var parameters = words.Skip(1 + plain.Count).Where(w => !IsParams(w)).Select(Assignment).ToList();
        Line(string.Join(' ', [name, .. nodes, CalledName(plain[^1], parameters.Count > 0), .. parameters]));
    }

    private void WriteSpecialFunction(string name, List<string> words)
    {
        // Some lines have the sign of a continuation in their middle.
        words.RemoveAll(w => w == "+");
        if (words.Count < 10)
        {
            throw new UnsupportedModelException($"the part {words[0]}, which is not complete");
        }

        switch (words[9].ToUpperInvariant())
        {
            case "OTA":
                WriteTransconductance(name, words);
                break;
            case "SCHMITT" or "SRFLOP" or "DFLOP" or "BUF" or "AND" or "OR" or "XOR":
                WriteLogic(name, words);
                break;
            case "VARISTOR":
                WriteVaristor(name, words);
                break;
            case var other:
                throw new UnsupportedModelException($"LTspice's special function {other}");
        }
    }

    /// <summary>
    /// The state of a flip-flop, as the voltage of a capacitor that keeps itself at 0 or 1. An SRFLOP is set by the first pin and
    /// reset by the second, which wins. A DFLOP takes its first pin when the third one rises; the fourth sets it and the fifth resets
    /// it, and while both are high it stays as it is.
    /// </summary>
    /// <param name="state">What its nodes' names begin with.</param>
    /// <param name="isClocked">Whether it is a DFLOP.</param>
    /// <param name="input">The condition that a pin is high, or null for one that is not connected.</param>
    /// <param name="isSet">Whether it starts high.</param>
    /// <param name="settle">The time constant of a change, in seconds.</param>
    private void WriteFlipFlop(string state, bool isClocked, Func<int, string?> input, bool isSet, double settle)
    {
        void Store(string node, string target) => Line(
            $"B{node} 0 {node} I=0.001*(({target})-V({node}))\nC{node} {node} 0 {(Term)(settle / 1000)}\n.ic V({node})={(isSet ? 1 : 0)}");
        static string Kept(string node) => $"(V({node})>0.5?1:0)";

        var output = state + "_in";
        if (!isClocked)
        {
            Store(output, $"{input(1) ?? "(0>1)"}?0:({input(0) ?? "(0>1)"}?1:{Kept(output)})");
            return;
        }

        // The first stage follows the data while the clock is low, the second follows the first one while it is high. The clock comes
        // a little later than the data, because LTspice takes data that change together with it.
        string Forced(string node, string otherwise)
        {
            var (preset, clear) = (input(3), input(4));
            return (preset, clear) switch
            {
                (null, null) => otherwise,
                (null, _) => $"{clear}?0:({otherwise})",
                (_, null) => $"{preset}?1:({otherwise})",
                _ => $"{preset}?({clear}?{Kept(node)}:1):({clear}?0:({otherwise}))",
            };
        }

        var (first, clock) = (state + "_data", state + "_clock");
        Line($"B{clock}_now {clock}_now 0 V={(input(2) is { } rises ? $"{rises}?1:0" : "0")}\nR{clock} {clock}_now {clock} 1k noisy=0\nC{clock} {clock} 0 {(Term)(settle * 3 / 1000)}");
        Store(first, Forced(first, $"V({clock})>0.5?{Kept(first)}:{(input(0) is { } data ? $"({data}?1:0)" : "1")}"));
        Store(output, Forced(output, $"V({clock})>0.5?{Kept(first)}:{Kept(output)}"));
    }

    /// <summary>
    /// LTspice's Schmitt trigger, gates and flip-flops: a state of 0 or 1, and the outputs that follow it, pin 7 and the inverted pin 6, both
    /// against pin 8. Pins on the node of pin 8 count as not connected.
    /// </summary>
    private void WriteLogic(string name, List<string> words)
    {
        var nodes = Nodes(words, 8);
        var type = words[9].ToUpperInvariant();
        var extras = Extras(words, words.Skip(10), "vt", "vh", "ref", "vhigh", "vlow", "rout", "rhigh", "rlow", "trise", "tfall", "tau", "cout", "td", "ic");
        var isFlipFlop = type is "SRFLOP" or "DFLOP";
        if (extras.ContainsKey("ic") && !isFlipFlop)
        {
            // The state in which it starts, until the inputs are looked at.
            _ignored.Add("ic");
        }

        Term Get(string parameter, Term otherwise) => extras.TryGetValue(parameter, out var text) ? TermOf(text) : otherwise;
        Term? Maybe(params string[] parameters) => parameters.Where(extras.ContainsKey).Select(p => (Term?)TermOf(extras[p])).FirstOrDefault(t => t is { IsZero: false });
        var (high, low) = (Get("vhigh", 1), Get("vlow", 0));
        var middle = (high + low) / 2;
        var common = nodes[7];
        var (rise, fall) = (Maybe("trise", "tfall"), Maybe("tfall", "trise"));

        // The state follows with a short time constant, so that no step has to be infinitely short.
        var settle = Math.Clamp(new[] { rise, fall }.Min(t => t?.Number / 50) ?? 1e-9, 1e-13, 1e-9);
        var state = $"{Added}state_{name}";
        if (type == "SCHMITT")
        {
            var threshold = Get("vt", Get("ref", middle));
            var width = Get("vh", threshold.Number is { } t ? Math.Abs(t) * 0.05 : new Term(null, $"(0.05*abs({threshold}))"));
            WriteComparator(state + "_in", nodes[0], nodes[1], threshold, width, settle);
        }
        else if (isFlipFlop)
        {
            var level = Get("ref", middle);
            var start = extras.ContainsKey("ic") ? Get("ic", 0) - middle : 0;
            var isSet = start.Number is { } s ? s > 0 : throw new UnsupportedModelException($"an 'ic' that is not a number for the part {words[0]}");
            WriteFlipFlop(state, type == "DFLOP", pin => nodes[pin] == common ? null : $"({new Term(null, Voltage(nodes[pin], common)) - level}>=0)", isSet, settle);
        }
        else
        {
            // Null for an input that is not connected.
            var level = Get("ref", middle);
            var inputs = nodes.Take(5).Where(n => n != common).Select(n => $"({new Term(null, Voltage(n, common)) - level}>=0?1:0)").ToList();
            var value = (type, inputs.Count) switch
            {
                ("AND", 0) => "1",
                (_, 0) => "0",
                ("AND", _) => string.Join('*', inputs),
                ("XOR", _) => $"(abs({string.Join('+', inputs)}-1)<0.5?1:0)",
                _ => $"min({string.Join('+', inputs)},1)",
            };
            Line($"B{state}_in {state}_in 0 V={value}");
        }

        if (Maybe("td") is { } delay)
        {
            // It has to stay in the new state for that long: a capacitor for each state that charges through a
            // resistor, and starts anew when the state ends.
            foreach (var (ramp, isHigh) in new[] { ("up", ">"), ("down", "<") })
            {
                var v = $"V({state}_{ramp})";
                Line($"B{state}_{ramp} 0 {state}_{ramp} I=(V({state}_in){isHigh}0.5?{(Term)1e-9 / delay}*(1-{v}):-{v})\nC{state}_{ramp} {state}_{ramp} 0 1n");
            }

            WriteComparator(state + "_late", state + "_up", state + "_down", 0, 1 - Math.Exp(-1), settle);
        }

        Line($"B{state} {state}_out 0 V=V({state}_{(Maybe("td") is null ? "in" : "late")})\nR{state} {state}_out {state} 1k noisy=0\nC{state} {state} 0 {Term.Of(settle / 1e3)}");
        foreach (var (pin, from, to) in new[] { (7, low, high), (6, high, low) })
        {
            if (nodes[pin - 1] != common)
            {
                WriteLogicOutput($"{name}_{pin}", nodes[pin - 1], common, state, from, to);
            }
        }

        void WriteLogicOutput(string id, string node, string to8, string by, Term atZero, Term atOne)
        {
            var v = new Term(null, Voltage(node, to8));
            var s = new Term(null, $"V({by})");
            var target = atZero + ((atOne - atZero) * s);

            // The resistance belongs to the level, vhigh or vlow, of this output.
            Term? Conductance(Term? otherwise)
            {
                var (atHigh, atLow) = (Maybe("rhigh", "rout") is { } h ? (Term)1 / h : otherwise, Maybe("rlow", "rout") is { } l ? (Term)1 / l : otherwise);
                if (atHigh is null && atLow is null)
                {
                    return null;
                }

                var (first, second) = (node == nodes[6] ? atLow : atHigh, node == nodes[6] ? atHigh : atLow);
                return first == second ? first : (first ?? 0) + (((second ?? 0) - (first ?? 0)) * s);
            }

            if (rise is { } up && fall is { } down)
            {
                if (Maybe("tau") is not null)
                {
                    throw new UnsupportedModelException($"both tau and trise for the part {words[0]}");
                }

                // Like LTspice: 0.1 uF charged through a resistor, with a current that makes the slope.
                const double Capacitance = 1e-7;
                var swing = Term.Call("abs", Math.Abs, high - low);
                var g = (up + down) * (Capacitance * 10) / (up * down);
                var wanted = (target - v) * g;

                // Without the limits in the operating point, where they would leave the voltage open.
                var current = $"(time>0?max(min({wanted},{swing * Capacitance / up}),{(Term)0 - (swing * Capacitance / down)}):{wanted})";
                Line($"C{Added}{id} {node} {to8} {Capacitance.ToString(CultureInfo.InvariantCulture)}");
                Line($"B{Added}{id} {to8} {node} I={(Conductance(null) is { } load ? $"{current}-{v * load}" : current)}");
                return;
            }

            Line($"B{Added}{id} {to8} {node} I={(target - v) * Conductance(1)!.Value}");
            Term capacitance = Maybe("cout") ?? 0;
            if (Maybe("tau") is { } tau)
            {
                capacitance += tau / 2 * (((Term)1 / (Maybe("rhigh", "rout") ?? 1)) + ((Term)1 / (Maybe("rlow", "rout") ?? 1)));
            }

            if (!capacitance.IsZero)
            {
                Line($"C{Added}{id} {node} {to8} {{{capacitance}}}");
            }
        }
    }

    /// <summary>A node that is at 1 V from <paramref name="threshold"/> plus <paramref name="width"/> on, and at 0 V from it minus that.</summary>
    private void WriteComparator(string node, string plus, string minus, Term threshold, Term width, double settle)
    {
        if (width.Number < 0)
        {
            throw new UnsupportedModelException("a Schmitt trigger with a negative hysteresis");
        }

        // A capacitor keeps it in between, at 0 in the operating point. ngspice's own switch would do too, but it stops with too
        // small a time step when the input jumps.
        var x = Voltage(plus, minus);
        Line($"B{node} 0 {node} I=0.001*(({x}>=({threshold + width})?1:({x}<=({threshold - width})?0:(time>0?(V({node})>0.5?1:0):0)))-V({node}))\nC{node} {node} 0 {(Term)(settle / 1000)}");
    }

    /// <summary>LTspice's varistor: it conducts between the pins 7 and 8 from the voltage between the pins 1 and 2 on, both ways.</summary>
    private void WriteVaristor(string name, List<string> words)
    {
        var nodes = Nodes(words, 8);
        var table = words.Skip(10).FirstOrDefault(w => w.StartsWith("table", StringComparison.OrdinalIgnoreCase));
        var extras = Extras(words, words.Skip(10).Where(w => w != table), "rclamp", "rout");
        var limit = table is null ? $"abs({Voltage(nodes[0], nodes[1])})" : _expression.Table(Voltage(nodes[1], nodes[0]), Points(table["table".Length..].TrimStart('=', ' ')));
        var v = Voltage(nodes[6], nodes[7]);
        var g = (Term)1 / (extras.TryGetValue("rclamp", out var clamp) ? TermOf(clamp) : 1);
        Line($"B{Added}{name} {nodes[6]} {nodes[7]} I={g * new Term(null, $"(max({v}-{limit},0)-max(-{v}-{limit},0))")}");
        Line($"R{Added}gmin_{name} {nodes[6]} {nodes[7]} 1e12 noisy=0");
        if (IsGiven(extras, "rout"))
        {
            Line($"R{Added}rout_{name} {nodes[6]} {nodes[7]} {Value(extras["rout"])} noisy=0");
        }
    }

    /// <summary>
    /// LTspice's <c>OTA</c>: a current into pin 7 and out of pin 8, by the voltage between the pins 1 and 2 times that between 3 and 4, if
    /// one of those is used. It goes up to a largest current, and the voltage at the output to a largest and smallest one.
    /// </summary>
    private void WriteTransconductance(string name, List<string> words)
    {
        var nodes = Nodes(words, 8);
        var extras = Extras(words, WithoutSpacedNoise(words.Skip(10)), "g", "ref", "iout", "isource", "isrc", "isink", "vhigh", "vlow", "epsilon", "rclamp", "rout", "cout", "linear", "asym", "en", "enk", "in", "ink", "incm", "incmk");
        _leavesOutNoise |= new[] { "en", "in", "incm" }.Any(n => IsGiven(extras, n));
        var (plus, minus) = (nodes[6], nodes[7]);

        // Pins on the common count as not connected.
        bool IsUsed(int pin) => nodes[pin] != minus;
        if (IsUsed(4) || IsUsed(5))
        {
            throw new UnsupportedModelException($"more pins of the OTA {words[0]} than Melange knows");
        }

        if (plus == minus)
        {
            // It is there for its noise only.
            return;
        }

        Term Get(string parameter, Term otherwise) => extras.TryGetValue(parameter, out var text) ? TermOf(text) : otherwise;
        var input = new Term(null, nodes[0] == nodes[1] ? "0" : Voltage(nodes[0], nodes[1])) - Get("ref", 0);
        if (IsUsed(2) || IsUsed(3))
        {
            input *= new Term(null, Voltage(nodes[2], nodes[3]));
        }

        var g = Get("g", 1);
        var most = Get("iout", 10e-6);
        var source = Get("isource", Get("isrc", most));
        var sink = Get("isink", (Term)0 - most);
        Term Limited(Term limit) => limit.Number is >= 1e30 ? g * input : limit * new Term(null, $"tanh({g * input / limit})");
        var current = extras.ContainsKey("linear") ? g * input
            : extras.ContainsKey("asym") ? new Term(null, $"({input}>0?{Limited((Term)0 - sink)}:{Limited(source)})")
            : Limited((source - sink) / 2) - ((source + sink) / 2);
        var output = new Term(null, Voltage(plus, minus));
        var clamp = (Term)1 / Get("rclamp", 1);
        if (Get("vhigh", 2) is { Number: null or < 1e30 } high)
        {
            current += LTspiceFormula.Conducts(output - high, clamp, Get("epsilon", 0), null);
        }

        if (Get("vlow", 0) is { Number: null or > -1e30 } low)
        {
            current -= LTspiceFormula.Conducts(low - output, clamp, Get("epsilon", 0), null);
        }

        Line($"B{Added}{name} {plus} {minus} I={current}");
        foreach (var (extra, letter, end) in new[] { ("rout", 'R', " noisy=0"), ("cout", 'C', "") })
        {
            if (IsGiven(extras, extra) && TermOf(extras[extra]).Number is null or < 1e30)
            {
                Line($"{letter}{Added}{extra}_{name} {plus} {minus} {Value(extras[extra])}{end}");
            }
        }

        // What LTspice has everywhere, so that a node with only capacitors has a voltage.
        Line($"R{Added}gmin_{name} {plus} {minus} 1e12 noisy=0");
    }

    // ---- Names ----

    private static string Node(string name) =>
        name.Equals("gnd", StringComparison.OrdinalIgnoreCase) ? "0"
        : name.StartsWith("$G_", StringComparison.OrdinalIgnoreCase) ? throw new UnsupportedModelException($"the global node {name}")
        : PlainName().IsMatch(name) ? name
        : "n" + Added + Spelled(name);

    private static string PartName(string name) => PlainName().IsMatch(name) ? name : name[0] + Added + Spelled(name);

    /// <summary>A name with the characters that mean something in an expression as their numbers.</summary>
    /// <summary>What a line that calls the subcircuit has to name: ngspice does not find a name with a dot when the line gives parameters.</summary>
    public static string CalledName(string subcircuit, bool hasParameters) =>
        hasParameters && subcircuit.Contains('.', StringComparison.Ordinal) ? Added + Spelled(subcircuit) : subcircuit;

    private static string Spelled(string name) =>
        string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : $"_{((int)c).ToString("x", CultureInfo.InvariantCulture)}_"));

    [GeneratedRegex(@"^\(\s*([^\s(),=]+)[\s,]+([^\s(),=]+)\s*\)$", RegexOptions.CultureInvariant)]
    private static partial Regex NodePair();

    [GeneratedRegex(@"^\S+( [^\s=(]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex BlockName();

    [GeneratedRegex(@"^\w+$", RegexOptions.CultureInvariant | RegexOptions.ECMAScript)]
    private static partial Regex PlainName();

    /// <summary>A number with what may follow it.</summary>
    [GeneratedRegex(@"^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?[A-Za-z]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Plain();

    [GeneratedRegex(@"(?<![\w.])I(?<kind>[dgscbe]?)\s*\(\s*(?<part>[^\s(),]+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CurrentOf();

    [GeneratedRegex(@"\bV\(([^(),]+)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VoltageOf();

    [GeneratedRegex(@"^\.func\s+(?<name>[A-Za-z_]\w*)\s*\((?<arguments>[^()]*)\)[\s=]*(?<body>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Function();

    [GeneratedRegex(@"(?<![\w.])x(?![\w(])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChargeVoltage();

    [GeneratedRegex(@"\{[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex Braces();

    // The expression goes on until the next parameter.
    [GeneratedRegex(@"^(?<kind>[IV])=(?<value>.+?)(?<extras>(\s+(rpar|cpar|rser|ic|tripdv|tripdt|laplace|window|nfft|mtol|delay|vprxover|m)=\S+|\s+(noiseless|nojacob))*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BehaviouralValue();

    [GeneratedRegex(@"^table\s*(?<x>\{[^{}]*\})\s*=?\s*(?<points>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OwnTable();

    [GeneratedRegex(@"^poly\s*\(\s*(\d+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PolyCount();
}
