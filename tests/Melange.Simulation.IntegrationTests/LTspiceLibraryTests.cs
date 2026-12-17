using Melange.Library.Sources;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.Simulation.IntegrationTests;

/// <summary>Reads the installed LTspice library. Skipped where LTspice is not installed; never run in CI.</summary>
[Trait("Requires", "ltspice")]
public sealed class LTspiceLibraryTests : IDisposable
{
    private readonly string _state = Path.Combine(Path.GetTempPath(), "melange-integration", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_state))
        {
            Directory.Delete(_state, recursive: true);
        }
    }

    [Fact]
    public async Task Every_installed_symbol_loads_and_unmapped_items_are_logged()
    {
        var installation = (await new LTspiceBackend().DetectAsync(TestContext.Current.CancellationToken)).FirstOrDefault();
        var source = LTspiceLibrarySource.For(installation, null, _state);
        Assert.SkipWhen(source is null, "LTspice or its library is not installed.");

        var catalog = new LibraryCatalog();
        catalog.Add(source!);
        await catalog.ScanAsync(TestContext.Current.CancellationToken);

        Assert.Empty(catalog.Diagnostics);
        Assert.Contains(catalog.Parts, p => p.Name == "res");
        Assert.Contains(catalog.Parts, p => p.Name == "cap");
        Assert.Contains(catalog.Parts, p => p.Name == "voltage");
        foreach (var part in catalog.Parts)
        {
            Assert.NotNull(catalog.FindSymbol(part.Reference));
            Assert.NotNull(catalog.Find(part.Reference));
        }

        Assert.NotEmpty(source!.ModelsOf("D"));
        Assert.NotEmpty(source.ModelsOf("NPN"));
        TestContext.Current.SendDiagnosticMessage($"{catalog.Parts.Count} parts; log at {Path.Combine(_state, LTspiceLibrarySource.LogFileName)}");
    }
}
