using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Melange.Core.Geometry;
using Melange.Library.Basic;
using Melange.Library.Sources;
using Melange.Library.Symbols;

namespace Melange.Library.Tests;

public sealed class LibraryCatalogTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("melange-library-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Basic_parts_are_available_without_scanning()
    {
        var catalog = LibraryCatalog.CreateBasic();

        Assert.Equal(BasicLibrary.All.Select(d => d.Name), catalog.Parts.Select(p => p.Name));
        Assert.All(catalog.Parts, p => Assert.Equal(BasicLibrary.SourceId, p.Source));
        Assert.Same(BasicLibrary.Resistor, catalog.Find("melange-basic:resistor"));
        Assert.Same(BasicSymbols.Find("resistor"), catalog.FindSymbol("MELANGE-BASIC:Resistor"));
        Assert.Null(catalog.Find("melange-basic:nothing"));
        Assert.Null(catalog.Find("ltspice:res"));
        Assert.Null(catalog.Find("no-colon"));
    }

    [Fact]
    public async Task Scanned_parts_stream_in_and_sources_may_share_names()
    {
        var catalog = LibraryCatalog.CreateBasic();
        var slow = new FakeSource("slow", [["resistor", "diode"], ["npn"]]);
        catalog.Add(slow);
        var batches = new ConcurrentQueue<int>();
        catalog.PartsAdded += (_, e) => batches.Enqueue(e.Parts.Count);

        var basic = BasicLibrary.All.Count;
        Assert.Equal(basic, catalog.Parts.Count);
        await catalog.ScanAsync(TestContext.Current.CancellationToken);

        Assert.Equal([2, 1], batches);
        Assert.Equal(basic + 3, catalog.Parts.Count);
        Assert.Equal(["melange-basic", "slow"], catalog.Parts.Where(p => p.Name == "resistor").Select(p => p.Source));
        Assert.Equal("slow:diode", catalog.Find("slow:diode")!.Reference);
    }

    [Fact]
    public async Task Whoever_needs_every_part_can_wait_for_a_scan_that_goes_on()
    {
        var catalog = new LibraryCatalog();
        await catalog.WhenScannedAsync();
        catalog.Add(new FakeSource("slow", [["a"], ["b"]]));
        catalog.Add(new FakeSource("broken", [["c"]], fail: true));

        _ = catalog.ScanAsync(TestContext.Current.CancellationToken);
        _ = catalog.ScanAsync(TestContext.Current.CancellationToken);
        await catalog.WhenScannedAsync();

        Assert.Equal(["slow:a", "slow:b"], catalog.Parts.Select(p => p.Reference));
    }

    [Fact]
    public async Task A_replaced_source_takes_its_parts_with_it()
    {
        var catalog = new LibraryCatalog();
        catalog.Add(new FakeSource("fake", [["a", "b"]]));
        catalog.Add(new FakeSource("other", [["a"]]));
        await catalog.ScanAsync(TestContext.Current.CancellationToken);

        catalog.Replace(new FakeSource("fake", [["b", "c"]]));
        await catalog.ScanAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["other:a", "fake:b", "fake:c"], catalog.Parts.Select(p => p.Reference));
        Assert.Equal(["other", "fake"], catalog.Sources.Select(s => s.Id));
    }

    [Fact]
    public async Task Scanning_twice_lists_parts_once()
    {
        var catalog = new LibraryCatalog();
        var source = new FakeSource("fake", [["a", "a", "b"]]);
        catalog.Add(source);

        await catalog.ScanAsync(TestContext.Current.CancellationToken);
        await catalog.ScanAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, source.Scans);
        Assert.Equal(["a", "b"], catalog.Parts.Select(p => p.Name));
    }

    [Fact]
    public async Task A_failing_source_is_reported_and_others_still_scan()
    {
        var catalog = new LibraryCatalog();
        catalog.Add(new FakeSource("broken", [["x"]], fail: true));
        catalog.Add(new FakeSource("good", [["y"]]));

        await catalog.ScanAsync(TestContext.Current.CancellationToken);

        Assert.Contains(catalog.Parts, p => p.Reference == "good:y");
        var diagnostic = Assert.Single(catalog.Diagnostics);
        Assert.Equal(LibraryCatalog.ScanFailedCode, diagnostic.Code);
        Assert.Contains("broken", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parts_load_before_they_are_listed()
    {
        var catalog = new LibraryCatalog();
        catalog.Add(new FakeSource("fake", [["later"]]));

        Assert.Empty(catalog.Parts);
        Assert.NotNull(catalog.Find("fake:later"));
        Assert.NotNull(catalog.FindSymbol("fake:later"));
    }

    [Fact]
    public void Sources_need_unique_ids()
    {
        var catalog = LibraryCatalog.CreateBasic();

        Assert.Throws<ArgumentException>(() => catalog.Add(BasicLibrarySource.Instance));
    }

    [Fact]
    public void Search_matches_every_word_and_ranks_name_prefixes_first()
    {
        var catalog = LibraryCatalog.CreateBasic();

        Assert.Equal(["rfport", "current", "voltage"], catalog.Search("source").Select(p => p.Name));
        Assert.Equal(["capacitor"], catalog.Search("cap passive").Select(p => p.Name));
        Assert.Equal("inductor", catalog.Search("IND")[0].Name);
        Assert.Equal(BasicLibrary.All.Count, catalog.Search("  ").Count);
        Assert.Empty(catalog.Search("zzz"));
    }

    [Fact]
    public async Task Search_gives_every_match_and_ranks_by_the_name_without_folders()
    {
        var catalog = new LibraryCatalog();
        catalog.Add(new FakeSource("many", [[.. Enumerable.Range(0, 5000).Select(i => $"LongFolder/part{i}"), "A/xpart1", "LongFolder/part"]]));
        await catalog.ScanAsync(TestContext.Current.CancellationToken);

        Assert.Equal(5002, catalog.Search("").Count);
        var found = catalog.Search("part");
        Assert.Equal(5002, found.Count);
        Assert.Equal("LongFolder/part", found[0].Name);
        Assert.Equal("A/xpart1", found[^1].Name);
    }

    [Fact]
    public void Basic_parts_have_a_category_of_their_kind()
    {
        var categories = LibraryCatalog.CreateBasic().Parts.ToDictionary(p => p.Name, p => p.Category);

        Assert.Equal(PartCategories.Passives, categories["inductor"]);
        Assert.Equal(PartCategories.Sources, categories["voltage"]);
        Assert.Equal(PartCategories.Ground, categories["ground"]);
        Assert.Equal(PartCategories.Semiconductors, categories["nmos"]);
        Assert.Equal(PartCategories.FunctionBlocks, categories["integrator"]);
        Assert.All(categories.Values, c => Assert.Contains(c, PartCategories.Basic));
    }

    [Fact]
    public async Task A_second_start_reads_unchanged_files_from_the_cache()
    {
        var files = _folder.CreateSubdirectory("lib");
        File.WriteAllText(Path.Combine(files.FullName, "a.part"), "r1\nr2");
        File.WriteAllText(Path.Combine(files.FullName, "b.part"), "c1");
        var cachePath = Path.Combine(_folder.FullName, "state", "fake.json");

        var first = await ScanFolder(files, cachePath);
        Assert.Equal(2, first.Source.Parses);
        Assert.Equal(["c1", "r1", "r2"], first.Catalog.Parts.Select(p => p.Name).Order());

        var second = await ScanFolder(files, cachePath);
        Assert.Equal(0, second.Source.Parses);
        Assert.Equal(first.Catalog.Parts, second.Catalog.Parts);

        File.WriteAllText(Path.Combine(files.FullName, "b.part"), "c1\nc2 extra");
        File.Delete(Path.Combine(files.FullName, "a.part"));
        var third = await ScanFolder(files, cachePath);
        Assert.Equal(1, third.Source.Parses);
        Assert.Equal(["c1", "c2"], third.Catalog.Parts.Select(p => p.Name));
    }

    [Fact]
    public void A_corrupt_cache_is_ignored()
    {
        var path = Path.Combine(_folder.FullName, "cache.json");
        File.WriteAllText(path, "{ not json");
        var file = new FileInfo(Path.Combine(_folder.FullName, "x.part"));
        File.WriteAllText(file.FullName, "x");

        var cache = LibraryScanCache.Load(path, "fake");

        Assert.False(cache.TryGet(file, out _));
        cache.Set(file, [new PartInfo("fake", "x")]);
        cache.Save();
        Assert.True(LibraryScanCache.Load(path, "fake").TryGet(file, out var parts));
        Assert.Equal("x", Assert.Single(parts).Name);
        Assert.False(LibraryScanCache.Load(path, "other").TryGet(file, out _));
    }

    private static async Task<(LibraryCatalog Catalog, FolderSource Source)> ScanFolder(DirectoryInfo folder, string cachePath)
    {
        var catalog = new LibraryCatalog();
        var source = new FolderSource(folder, cachePath);
        catalog.Add(source);
        await catalog.ScanAsync(TestContext.Current.CancellationToken);
        return (catalog, source);
    }

    private static SymbolDefinition Box(string source, string name) =>
        new(source, name, [new("1", GridPoint.Origin)], [new SymbolRect(new GridPoint(-16, -16), new GridPoint(16, 16))]);

    private static ComponentDefinition Definition(string source, string name) =>
        new(source, name, "X", [new("1", GridPoint.Origin)], [], "{name} {nodes}");

    /// <summary>A source that lists fixed batches, optionally failing after the first.</summary>
    private sealed class FakeSource(string id, string[][] batches, bool fail = false) : ILibrarySource
    {
        public int Scans { get; private set; }

        public string Id => id;

        public string DisplayName => id;

        public IReadOnlyList<PartInfo>? ImmediateParts => null;

        public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Scans++;
            foreach (var batch in batches)
            {
                await Task.Yield();
                if (fail)
                {
                    throw new IOException("disk on fire");
                }

                yield return [.. batch.Select(n => new PartInfo(id, n))];
            }
        }

        public ComponentDefinition? LoadDefinition(string name) => Definition(id, name);

        public SymbolDefinition? LoadSymbol(string name) => Box(id, name);
    }

    /// <summary>A source reading <c>*.part</c> files, one part name per line, through a scan cache.</summary>
    private sealed class FolderSource(DirectoryInfo folder, string cachePath) : ILibrarySource
    {
        public int Parses { get; private set; }

        public string Id => "fake";

        public string DisplayName => "Fake";

        public IReadOnlyList<PartInfo>? ImmediateParts => null;

        public async IAsyncEnumerable<IReadOnlyList<PartInfo>> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var cache = LibraryScanCache.Load(cachePath, Id);
            foreach (var file in folder.EnumerateFiles("*.part").OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                if (!cache.TryGet(file, out var parts))
                {
                    Parses++;
                    var lines = await File.ReadAllLinesAsync(file.FullName, cancellationToken);
                    parts = [.. lines.Select(l => new PartInfo(Id, l.Split(' ')[0], l))];
                    cache.Set(file, parts);
                }

                yield return parts;
            }

            cache.Save();
        }

        public ComponentDefinition? LoadDefinition(string name) => Definition(Id, name);

        public SymbolDefinition? LoadSymbol(string name) => Box(Id, name);
    }
}
