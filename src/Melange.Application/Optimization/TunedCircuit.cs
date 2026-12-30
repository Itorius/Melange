using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Library;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Schematic.Hierarchy;

namespace Melange.Application.Optimization;

/// <summary>A value of the schematic that the optimizer changes.</summary>
/// <param name="Name">The part or parameter, as the user calls it.</param>
/// <param name="Unit">The unit of a part's value, when it has one.</param>
/// <param name="Object">The part, the directive that defines the parameter, or what stands for a parameter of the sheet.</param>
/// <param name="Sheet">The sheet that is on.</param>
/// <param name="Range">Its value and the values it may have.</param>
internal sealed record TunedValue(string Name, Unit? Unit, ObjectId Object, ObjectId Sheet, SearchVariable Range)
{
    public bool IsParameter { get; init; }
}

/// <summary>
/// A schematic with some of its values to be chosen. One set of values is written into the parts themselves. Several
/// are simulated in one run: a parameter counts the sets, and the parts and parameters look their value up in a table.
/// </summary>
internal sealed partial class TunedCircuit
{
    private const string Prefix = "melange_opt_";
    private const string CounterName = Prefix + "set";
    private const int SetsPerLine = 4;

    private readonly SchematicDocument _schematic;
    private readonly SimulationProfile _profile;

    private TunedCircuit(SchematicDocument schematic, SimulationProfile profile, ImmutableArray<TunedValue> values)
    {
        _schematic = schematic;
        _profile = profile;
        Values = values;
    }

    public ImmutableArray<TunedValue> Values { get; }

    /// <summary>Finds the values the settings name; null, with the reasons, when they cannot be changed.</summary>
    /// <param name="schematic">The schematic.</param>
    /// <param name="profile">The profile, without the optimizer's own way of repeating it: sweeps and tolerance runs are left out.</param>
    /// <param name="settings">What to change.</param>
    /// <param name="catalog">The parts.</param>
    /// <param name="diagnostics">Gets what is wrong.</param>
    public static TunedCircuit? Create(SchematicDocument schematic, SimulationProfile profile, OptimizationSettings settings, IComponentCatalog catalog, DiagnosticCollector diagnostics)
    {
        void Error(string message, params ObjectId[] objects) => diagnostics.Add(Diagnostic.Error(AnalysisCodes.Optimization, message).For(objects));

        foreach (var directive in schematic.Sheets.SelectMany(s => s.Directives).Where(d => d.Text.ReplaceLineEndings("\n").Split('\n').Any(l => l.TrimStart().StartsWith(".step", StringComparison.OrdinalIgnoreCase))))
        {
            Error("The optimizer cannot be combined with a .step directive; make it a sweep of the profile instead.", directive.Id);
        }

        var top = SheetHierarchy.Of(schematic).TopSheets;
        if (top.IsEmpty)
        {
            Error("The project has no sheet at the top level.");
            return null;
        }

        var map = MapOf(schematic, catalog);
        var blocks = BlockCatalog.For(catalog, schematic);
        var values = ImmutableArray.CreateBuilder<TunedValue>();
        foreach (var variable in settings.Variables)
        {
            var name = variable.Name.Trim();
            if (Find(name) is not { } found)
            {
                continue;
            }

            if (values.Any(v => v.Object == found.Object && !v.IsParameter && !found.IsParameter))
            {
                Error($"{name} is a part of a sheet that is used more than once; it is in the list already.", found.Object);
                continue;
            }

            if (RangeOf(variable, name, found.Range.Start) is { } range)
            {
                values.Add(found with { Range = range });
            }
        }

        if (diagnostics.HasErrors)
        {
            return null;
        }

        // A swept parameter may get its value from the sweep alone.
        var missing = profile.Sweeps
            .Where(s => s.Kind == SweepTargetKind.Parameter && top.All(t => t.FindParameter(s.Target) is null && !t.Directives.Any(d => Defines(d.Text, s.Target))))
            .Select(s => $".param {s.Target}={EngineeringNotation.FormatSpice(s.Spacing == SweepSpacing.List ? s.Values.FirstOrDefault() : s.Start)}")
            .ToList();
        if (missing.Count > 0)
        {
            schematic = schematic.UpdateSheet(top[0].Id, s => s.With(new Directive(ObjectId.NewId(), GridPoint.Origin, string.Join('\n', missing))));
        }

        return new TunedCircuit(schematic, profile with { Sweeps = [], Tolerance = null }, values.ToImmutable());

        TunedValue? Find(string name)
        {
            var element = map.Elements.Values.FirstOrDefault(e => string.Equals(e.DisplayName, name, StringComparison.OrdinalIgnoreCase));
            if (element is not null && schematic.FindSheetOf(element.Component) is { } sheet)
            {
                var part = sheet.Get<ComponentInstance>(element.Component);
                if (ValueOf(part, blocks) is not var (parameter, text))
                {
                    Error($"{name} has no value that can be changed. Give one of its settings a parameter, such as {{W}}, and optimize that.", part.Id);
                    return null;
                }

                if (!EngineeringNotation.TryParseNumber(text, out var number, out _))
                {
                    Error(element.Path.IsRoot
                        ? $"The value of {name} is not a number ({text}). Optimize the parameters in it instead."
                        : $"The value of {name} is not a number ({text}). If it comes from the block's settings, give those a parameter of the top sheet, such as {{Cx}}, and optimize that.", part.Id);
                    return null;
                }

                return new TunedValue(element.DisplayName, parameter.Unit, part.Id, sheet.Id, new SearchVariable(number, 0, 0));
            }

            foreach (var on in top)
            {
                if (on.FindParameter(name) is not { } parameter)
                {
                    continue;
                }

                if (parameter.Number is not { } number)
                {
                    Error($"{name} is worked out from an expression; optimize the parameters in it instead.", parameter.IdOn(on.Id));
                    return null;
                }

                return new TunedValue(name, null, parameter.IdOn(on.Id), on.Id, new SearchVariable(number, 0, 0)) { IsParameter = true };
            }

            foreach (var (sheetId, directive) in top.SelectMany(s => s.Directives.Select(d => (s.Id, d))))
            {
                if (!Defines(directive.Text, name))
                {
                    continue;
                }

                // Directives are in the simulator's notation, where 1M is a thousandth.
                if (NumberIn(directive.Text, name) is not { } number)
                {
                    Error($"{name} is worked out from an expression; optimize the parameters in it instead.", directive.Id);
                    return null;
                }

                return new TunedValue(name, null, directive.Id, sheetId, new SearchVariable(number, 0, 0)) { IsParameter = true };
            }

            Error(profile.Sweeps.Any(s => s.Kind == SweepTargetKind.Parameter && string.Equals(s.Target, name, StringComparison.OrdinalIgnoreCase))
                ? $"{name} has a value only in the sweep. Add {name} to the parameters of the sheet, so that the result has a place."
                : $"The schematic has no part or parameter named {name}.");
            return null;
        }

        SearchVariable? RangeOf(OptimizationVariable variable, string name, double start)
        {
            if (start == 0 && (variable.Min is null || variable.Max is null))
            {
                Error($"{name} is 0 now, so it needs a smallest and a largest value to try.");
                return null;
            }

            var (low, high) = start < 0 ? (start * 10, start / 10) : (start / 10, start * 10);
            var min = variable.Min ?? Math.Min(low, variable.Max is { } m && low >= m ? m / 10 : low);
            var max = variable.Max ?? Math.Max(high, variable.Min is { } n && high <= n ? n * 10 : high);
            if (!(max > min))
            {
                Error($"The largest value of {name} must be above its smallest.");
                return null;
            }

            if (variable.Values != PreferredValues.Any && (min <= 0 || PreferredSeries.Between(variable.Values, min, max).Length == 0))
            {
                Error(min <= 0 ? $"{name} needs a smallest value above 0 to be chosen from {variable.Values}." : $"There is no {variable.Values} value in the range of {name}.");
                return null;
            }

            return new SearchVariable(start, min, max, variable.Values);
        }
    }

    /// <summary>The names of everything the optimizer can change: parts with a number for their value, then parameters.</summary>
    public static ImmutableArray<string> Names(SchematicDocument schematic, IComponentCatalog catalog)
    {
        var blocks = BlockCatalog.For(catalog, schematic);
        var parts = MapOf(schematic, catalog).Elements.Values
            .Where(e => schematic.FindSheetOf(e.Component)?.Find(e.Component) is ComponentInstance part && ValueOf(part, blocks) is var (_, text) && EngineeringNotation.TryParseNumber(text, out _, out _))
            .OrderBy(e => e.Path.Blocks.Length).ThenBy(e => e.DisplayName, NaturalComparer.Instance)
            .Select(e => e.DisplayName);
        var top = SheetHierarchy.Of(schematic).TopSheets;
        var parameters = top.SelectMany(s => s.Directives)
            .SelectMany(d => ParameterText().Matches(WithoutComments(d.Text)).SelectMany(m => BlockParameters.Assignments(m.Groups["list"].Value)).Select(a => a.Name).Where(n => NumberIn(d.Text, n) is not null));
        return [.. parts.Concat(top.SelectMany(s => s.Parameters).Where(p => p.Number is not null).Select(p => p.Name)).Concat(parameters).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static SourceMap MapOf(SchematicDocument schematic, IComponentCatalog catalog) =>
        new Elaborator(catalog).Elaborate(schematic, new SimulationProfile("Names", new OperatingPoint()), "Names").Document.SourceMap;

    /// <summary>The setting that is the value of a part, such as its resistance, and its text; null when it has none that is a number.</summary>
    private static (ParameterDefinition Parameter, string Text)? ValueOf(ComponentInstance part, IComponentCatalog catalog) =>
        catalog.Find(part.Definition.ToString())?.FindParameter("value") is { Kind: ParameterKind.Number or ParameterKind.SourceValue } parameter
            ? (parameter, part.Properties.GetValueOrDefault(parameter.Name) is { } given && !string.IsNullOrWhiteSpace(given) ? given : parameter.Default ?? "")
            : null;

    /// <summary>The number a directive gives a parameter; null when it is an expression.</summary>
    private static double? NumberIn(string directive, string name) =>
        NumberOf(directive, name) is var (_, text) && EngineeringNotation.TryParseNumber(text, ScaleRules.Spice, out var number, out _) ? number : null;

    /// <summary>The circuit and profile that simulate sets of values, one step per set when there are several.</summary>
    public (SchematicDocument Schematic, SimulationProfile Profile) With(IReadOnlyList<double[]> sets)
    {
        if (sets is [var only])
        {
            return (EditFor(only).Apply(_schematic), _profile);
        }

        var names = Values.Select((_, i) => Prefix + (i + 1).ToString(CultureInfo.InvariantCulture)).ToList();
        var tables = names.Select((name, i) =>
        {
            var line = new StringBuilder($".param {name}={{table({CounterName}");
            for (var set = 0; set < sets.Count; set++)
            {
                line.Append(set % SetsPerLine == 0 && set > 0 ? "\n+ ," : ",")
                    .Append(set.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(sets[set][i].ToString("R", CultureInfo.InvariantCulture));
            }

            return line.Append(")}").ToString();
        });
        var schematic = Set([.. names.Select(n => $"{{{n}}}")], "Try values").Apply(_schematic);
        var sheet = SheetHierarchy.Of(schematic).TopSheets[0];
        return (
            schematic.UpdateSheet(sheet.Id, s => s.With(new Directive(ObjectId.NewId(), GridPoint.Origin, string.Join('\n', tables)))),
            _profile with { Sweeps = [ParameterSweep.Linear(SweepTargetKind.Parameter, CounterName, 0, sets.Count - 1, 1)] });
    }

    /// <summary>The edit that gives the schematic a set of values.</summary>
    public SchematicEdit EditFor(double[] values) => Set([.. values.Select(EngineeringNotation.FormatSpice)], "Apply optimized values");

    private CompositeEdit Set(IReadOnlyList<string> texts, string label) => new(label,
    [
        .. Values.Select((value, i) => value.IsParameter
            ? (SchematicEdit)new SetParameter(value.Sheet, value.Object, value.Name, texts[i])
            : new SetProperty(value.Sheet, value.Object, "value", texts[i])),
    ]);

    private static bool Defines(string directive, string name) => ParameterText().Matches(WithoutComments(directive))
        .Any(m => BlockParameters.Assignments(m.Groups["list"].Value).Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Where a directive has the number of a parameter; null when it does not give it one.</summary>
    private static (int Index, string Text)? NumberOf(string directive, string name)
    {
        foreach (var list in ParameterText().Matches(WithoutComments(directive)).Select(m => m.Groups["list"]))
        {
            // Not after a brace or parenthesis: there an equals sign is a comparison.
            var match = Regex.Match(list.Value, $@"(?<![\w.{{(]){Regex.Escape(name)}\s*=\s*(?<value>[^\s,{{}}'""()*/=]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var value = match.Groups["value"];
            if (match.Success && BlockParameters.Assignments(list.Value).Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) && a.Value == value.Value))
            {
                return (list.Index + value.Index, value.Value);
            }
        }

        return null;
    }

    /// <summary>The text with spaces for what follows a semicolon, so that places in it stay the same.</summary>
    private static string WithoutComments(string directive) => Comment().Replace(directive, m => new string(' ', m.Length));

    [GeneratedRegex(@";[^\r\n]*")]
    private static partial Regex Comment();

    /// <summary>Each <c>.param</c> card with its continuation lines.</summary>
    [GeneratedRegex(@"^[ \t]*\.params?[ \t]+(?<list>[^\r\n]*(?:\r?\n\+[^\r\n]*)*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ParameterText();

    /// <summary>Changes the number of a parameter, whether the sheet has it or a <c>.param</c> on it, and nothing else of the directive.</summary>
    private sealed record SetParameter(ObjectId SheetId, ObjectId DirectiveId, string Name, string Value) : SchematicEdit
    {
        public override string Label => $"Set {Name}";

        public override SchematicDocument Apply(SchematicDocument document)
        {
            ArgumentNullException.ThrowIfNull(document);
            return document.UpdateSheet(SheetId, sheet =>
            {
                var index = sheet.Parameters.FindIndex(p => string.Equals(p.Name, Name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    return sheet with { Parameters = sheet.Parameters.SetItem(index, sheet.Parameters[index] with { Value = Value }) };
                }

                var directive = sheet.Get<Directive>(DirectiveId);
                var (at, text) = NumberOf(directive.Text, Name) ?? throw new EditException($"{Name} no longer has a number for its value.");
                return sheet.With(directive with { Text = directive.Text.Remove(at, text.Length).Insert(at, Value) });
            });
        }
    }
}
