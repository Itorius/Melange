using System.Collections.Immutable;
using Melange.Core.Units;

namespace Melange.Schematic.Hierarchy;

/// <summary>
/// The parameters that part values on a sheet can use, with their values before a run: those of the sheet, as the blocks it
/// is seen through set them, and those of the top level.
/// </summary>
public sealed class ParameterScope
{
    private readonly Dictionary<string, Definition> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _working = new(StringComparer.OrdinalIgnoreCase);
    private readonly ParameterScope? _top;

    private ParameterScope(IEnumerable<Sheet> sheets, ParameterScope? top)
    {
        _top = top;
        foreach (var definition in sheets.SelectMany(DefinitionsOf))
        {
            // Which of two the simulator takes is its own matter.
            if (!_definitions.TryAdd(definition.Name, definition))
            {
                _definitions[definition.Name] = definition with { Value = null };
            }
        }
    }

    /// <param name="document">The document.</param>
    /// <param name="path">The blocks the sheet is seen through; the root for a top-level sheet.</param>
    public static ParameterScope Of(SchematicDocument document, BlockPath path)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(path);
        var top = new ParameterScope(SheetHierarchy.Of(document).TopSheets, null);
        var scope = top;
        foreach (var id in path.Blocks)
        {
            if (document.FindSheetOf(id)?.Find(id) is not ComponentInstance block || block.Definition.SheetId is not { } sheetId || document.FindSheet(sheetId) is not { } sheet)
            {
                break;
            }

            var inside = new ParameterScope([sheet], top);
            foreach (var parameter in BlockParameters.Of(sheet))
            {
                if (block.Properties.TryGetValue(parameter.Name, out var given) && !string.IsNullOrWhiteSpace(given))
                {
                    inside._definitions[parameter.Name] = new Definition(parameter.Name, given, ScaleRules.Melange, scope);
                }
            }

            scope = inside;
        }

        return scope;
    }

    /// <summary>The names, those of the sheet itself first.</summary>
    public ImmutableArray<string> Names =>
        [.. _definitions.Values.Select(d => d.Name).Concat(_top?._definitions.Values.Select(d => d.Name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The value of an expression, with or without braces; null when only the simulation knows it.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="of">The parameter the expression is the value of, which it cannot use itself.</param>
    public double? Evaluate(string? expression, string? of = null)
    {
        var added = of is not null && _working.Add(of);
        try
        {
            return ScalarExpression.Evaluate(expression, ValueOf);
        }
        finally
        {
            if (added)
            {
                _working.Remove(of!);
            }
        }
    }

    private double? ValueOf(string name)
    {
        if (!_definitions.TryGetValue(name, out var definition))
        {
            return _top?.ValueOf(name);
        }

        if (definition.Value is not { } value || !_working.Add(name))
        {
            return null; // not clear, or it needs itself
        }

        try
        {
            return EngineeringNotation.TryParseNumber(value, definition.Rules, out var number, out _) ? number : (definition.From ?? this).Evaluate(value);
        }
        finally
        {
            _working.Remove(name);
        }
    }

    private static IEnumerable<Definition> DefinitionsOf(Sheet sheet) =>
        sheet.Parameters.Select(p => new Definition(p.Name, p.Value, ScaleRules.Melange))
            .Concat(sheet.Directives.SelectMany(d => BlockParameters.In(d.Text)).Select(p => new Definition(p.Name, p.Value, ScaleRules.Spice)));

    /// <param name="Name">The name.</param>
    /// <param name="Value">The value as written; null when it is not clear.</param>
    /// <param name="Rules">How its number reads.</param>
    /// <param name="From">Where its expression belongs; null for the scope it is in.</param>
    private sealed record Definition(string Name, string? Value, ScaleRules Rules, ParameterScope? From = null);
}
