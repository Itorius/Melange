using Melange.Core.Diagnostics;

namespace Melange.Core.Tests.Diagnostics;

public class DiagnosticTests
{
    [Fact]
    public void Diagnostic_carries_objects_and_location()
    {
        var id = ObjectId.NewId();
        var diagnostic = Diagnostic.Error("erc.floating-pin", "Pin 2 of R1 is not connected.")
            .For(id)
            .At(new SourceLocation("rc.mproj", 12, 5, 3));

        Assert.True(diagnostic.IsError);
        Assert.Equal([id], diagnostic.Objects);
        Assert.Equal("rc.mproj(12,5): error erc.floating-pin: Pin 2 of R1 is not connected.", diagnostic.ToString());
    }

    [Fact]
    public void InLine_location_is_one_based()
    {
        Assert.Equal(new SourceLocation(null, 1, 3, 2), SourceLocation.InLine(2, 2));
        Assert.Equal("1:3", SourceLocation.InLine(2, 2).ToString());
    }

    [Fact]
    public void Collector_counts_errors()
    {
        var diagnostics = new DiagnosticCollector();
        diagnostics.Warning("w", "careful");
        Assert.False(diagnostics.HasErrors);

        diagnostics.Error("e1", "broken");
        diagnostics.AddRange([Diagnostic.Error("e2", "also broken"), Diagnostic.Info("i", "fyi")]);

        Assert.True(diagnostics.HasErrors);
        Assert.Equal(2, diagnostics.ErrorCount);
        Assert.Equal(["w", "e1", "e2", "i"], diagnostics.Select(d => d.Code));
        Assert.Equal(4, diagnostics.ToList().Count);
    }
}
