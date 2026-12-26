using System.Globalization;
using Melange.Core;
using Melange.Core.Diagnostics;
using Melange.Core.Geometry;
using Melange.Formats.LTspice.Schematics;
using Melange.Formats.LTspice.Symbols;
using Melange.Schematic;
using Melange.Schematic.Hierarchy;

namespace Melange.IO.Import;

/// <summary>What a symbol that stands for a schematic became.</summary>
/// <param name="Symbol">The symbol file.</param>
/// <param name="Sheet">The sheet made of the schematic, or null when there is a <paramref name="Problem"/>.</param>
/// <param name="Problem">Why there is no sheet, as a sentence.</param>
internal sealed record AscBlock(AsySymbol Symbol, ObjectId? Sheet, string? Problem = null);

/// <summary>
/// The schematics an LTspice schematic uses as blocks. LTspice's rule: a symbol file of type <c>BLOCK</c> without a
/// <c>Prefix</c> stands for the <c>.asc</c> with its name. Each file becomes one sheet, however often it is used.
/// </summary>
/// <param name="name">The name of the top sheet.</param>
/// <param name="file">The top schematic's file, or null when it has none; then nothing is a block.</param>
/// <param name="fileExists">Whether a file exists.</param>
/// <param name="readFile">Reads a file.</param>
/// <param name="report">Gets what could not be carried over.</param>
/// <param name="import">Makes a sheet of a schematic, given its name, its file and the pins of its symbol.</param>
internal sealed class AscBlocks(string name, string? file, Func<string, bool> fileExists, Func<string, byte[]> readFile, List<Diagnostic> report,
    Func<AscSchematic, string, string, IReadOnlyList<AsyPin>, AscBlocks, Sheet> import)
{
    // Paths ignore case, as they do on the systems LTspice runs on.
    private readonly Dictionary<string, AscBlock?> _bySymbol = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _open = new(file is null ? [] : [file], StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _names = new([name], StringComparer.OrdinalIgnoreCase);
    private readonly List<Sheet> _sheets = [];

    public Func<string, bool> FileExists { get; } = fileExists;

    /// <summary>The block for the symbol <paramref name="symbol"/> of a schematic in <paramref name="folder"/>; null when it is not one.</summary>
    /// <param name="folder">The schematic's folder; the folder of the top schematic is searched after it.</param>
    /// <param name="symbol">The symbol's name, with <c>/</c> between folders.</param>
    public AscBlock? Find(string folder, string symbol)
    {
        var top = Path.GetDirectoryName(file) ?? folder;
        var symbolFile = Locate(symbol + ".asy", folder, top);
        if (symbolFile is null)
        {
            return null;
        }

        // Not kept while its schematic is being read: a use inside it is a different answer than one outside.
        if (_bySymbol.TryGetValue(symbolFile, out var known))
        {
            return known;
        }

        AsySymbol read;
        try
        {
            read = AsyReader.Read(readFile(symbolFile));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (read.SymbolType != "BLOCK" || read.Attribute("Prefix") is not null)
        {
            return _bySymbol[symbolFile] = null;
        }

        var schematicName = Path.GetFileName(symbol) + ".asc";
        if (Locate(schematicName, Path.GetDirectoryName(symbolFile)!, top) is not { } schematicFile)
        {
            return _bySymbol[symbolFile] = new AscBlock(read, null, $"its schematic {schematicName} is not next to its symbol.");
        }

        if (!_open.Add(schematicFile))
        {
            return new AscBlock(read, null, $"its schematic {schematicName} contains itself.");
        }

        try
        {
            var sheet = import(AscReader.Read(readFile(schematicFile)), UniqueName(Path.GetFileNameWithoutExtension(schematicFile)), schematicFile, read.Pins, this);
            _sheets.Add(sheet);
            return _bySymbol[symbolFile] = new AscBlock(read, sheet.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return _bySymbol[symbolFile] = new AscBlock(read, null, $"its schematic {schematicName} could not be read: {e.Message}");
        }
        finally
        {
            _open.Remove(schematicFile);
        }
    }

    /// <summary>
    /// All sheets, <paramref name="top"/> first, with the parameters set on blocks declared on their sheets. LTspice does
    /// not need the declaration; in Melange it is what makes a parameter of a sheet.
    /// </summary>
    public SchematicDocument Finish(Sheet top)
    {
        // A block is read before the sheet that uses it is done, so from last to first users come before what they use.
        var document = _sheets.AsEnumerable().Reverse().Aggregate(SchematicDocument.Empty.AddSheet(top), (d, s) => d.AddSheet(s));
        foreach (var id in document.Sheets.Skip(1).Select(s => s.Id))
        {
            document = Declare(document, id);
        }

        return document;
    }

    private SchematicDocument Declare(SchematicDocument document, ObjectId id)
    {
        var sheet = document.GetSheet(id);
        var uses = document.Sheets.SelectMany(s => s.Components.Where(c => c.Definition.SheetId == id).Select(c => (Sheet: s.Id, Block: c))).ToList();
        var declared = BlockParameters.Of(sheet).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var computed = BlockParameters.Computed(sheet).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        foreach (var parameter in uses.SelectMany(u => u.Block.Properties.Keys).Where(p => !declared.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            var setters = uses.Where(u => u.Block.Properties.ContainsKey(parameter)).ToList();
            if (computed.Contains(parameter))
            {
                foreach (var (_, block) in setters)
                {
                    report.Add(Diagnostic.Warning(AscImporter.BlockCode,
                        $"{block.Designator} sets {parameter} to {block.Properties[parameter]}, but {sheet.Name} works it out itself. Make it a plain number there to set it from outside.").For(block.Id));
                }

                Change(setters, b => b.Remove(parameter));
                continue;
            }

            // Blocks that do not set it used the value from outside, so they still do.
            Change(uses.Where(u => !u.Block.Properties.ContainsKey(parameter)), b => b.Set(parameter, $"{{{parameter}}}"));
            var first = setters.Select(u => BlockParameters.Split($".param {parameter}={u.Block.Properties[parameter]}").Parameters).FirstOrDefault(p => !p.IsEmpty);
            missing.Add($".param {parameter}={(first.IsDefaultOrEmpty ? "0" : first[0].Default)}");
        }

        if (missing.Count > 0)
        {
            var bottom = GridRect.Bounds(sheet.Objects.Values.OfType<Wire>().SelectMany(w => new[] { w.A, w.B })
                .Concat(sheet.Components.Select(c => c.Position)).Concat(sheet.Directives.Select(d => d.Anchor)));
            var place = bottom is { } area ? new GridPoint(area.Min.X, area.Max.Y + 128) : GridPoint.Origin;
            document = document.UpdateSheet(id, s => s.With([new Directive(ObjectId.NewId(), place, string.Join('\n', missing))]));
        }

        return document;

        void Change(IEnumerable<(ObjectId Sheet, ComponentInstance Block)> blocks, Func<PropertyBag, PropertyBag> change)
        {
            foreach (var (on, block) in blocks.ToList())
            {
                var changed = block with { Properties = change(block.Properties) };
                document = document.UpdateSheet(on, s => s.With([changed]));
                uses[uses.IndexOf((on, block))] = (on, changed);
            }
        }
    }

    private string? Locate(string path, params string[] folders) => folders
        .Select(f => Path.GetFullPath(Path.Combine(f, path.Replace('/', Path.DirectorySeparatorChar))))
        .FirstOrDefault(FileExists);

    private string UniqueName(string wanted)
    {
        var unique = wanted;
        for (var n = 2; !_names.Add(unique); n++)
        {
            unique = $"{wanted} {n.ToString(CultureInfo.InvariantCulture)}";
        }

        return unique;
    }
}
