using Melange.Analysis;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.Application.Tests;

/// <summary>
/// The M3 definition of done: an RC low-pass (V, R, C, ground, label out) saves, reopens byte-identically and
/// matches the netlist golden, drawn from LTspice's parts and from melange-basic, without LTspice installed.
/// </summary>
public sealed class ProjectRoundTripTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static ComponentInstance Part(string reference, string designator, int x, int y, params (string, string)[] properties) =>
        new(ObjectId.NewId(), ComponentRef.Parse(reference), designator, new GridPoint(x, y)) { Properties = PropertyBag.Create(properties) };

    private static NetLabel Label(string name, int x, int y) => new(ObjectId.NewId(), new GridPoint(x, y), name);

    private static Wire Wire(int x1, int y1, int x2, int y2) => new(ObjectId.NewId(), new GridPoint(x1, y1), new GridPoint(x2, y2));

    /// <summary>The golden's circuit with melange-basic parts (as in the netlist tests).</summary>
    private static Sheet Basic() => new Sheet(ObjectId.NewId(), "Main").With(
    [
        Part("melange-basic:voltage", "V1", 0, 0, ("value", "PULSE(0 1 0 1n 1n 5m 10m)"), ("ac", "1")),
        Part("melange-basic:resistor", "R1", 100, 0, ("value", "1k")),
        Part("melange-basic:capacitor", "C1", 200, 64, ("value", "1u")),
        Part("melange-basic:ground", "G1", 0, 64),
        Part("melange-basic:ground", "G2", 200, 128),
        Wire(0, 0, 100, 0),
        Wire(100, 64, 200, 64),
        Label("in", 0, 0),
        Label("out", 200, 64),
    ]);

    /// <summary>
    /// The same circuit from LTspice's parts at their pin positions: V1 + (0,16), - (0,96); R1 A (64,16), B (64,96);
    /// C1 A (128,96), B (128,160). AC 1 is LTspice's Value2.
    /// </summary>
    private static Sheet LTspice() => new Sheet(ObjectId.NewId(), "Main").With(
    [
        Part("ltspice:voltage", "V1", 0, 0, ("value", "PULSE(0 1 0 1n 1n 5m 10m)"), ("value2", "AC 1")),
        Part("ltspice:res", "R1", 48, 0, ("value", "1k")),
        Part("ltspice:cap", "C1", 112, 96, ("value", "1u")),
        Part("melange-basic:ground", "G1", 0, 160),
        Part("melange-basic:ground", "G2", 128, 160),
        Wire(0, 16, 64, 16),
        Wire(64, 96, 128, 96),
        Wire(0, 96, 0, 160),
        Label("in", 0, 16),
        Label("out", 128, 96),
    ]);

    public static TheoryData<string> Flavours => ["basic", "ltspice"];

    [Theory]
    [MemberData(nameof(Flavours))]
    public void An_rc_low_pass_saves_reopens_byte_identically_and_matches_the_golden(string flavour)
    {
        var profile = new SimulationProfile("Transient", new Tran(new Time(5e-3), new Time(1e-6))) { Saves = ["V(out)", "V(in)"] };
        var project = new Project("RC low-pass")
        {
            Schematic = SchematicDocument.Empty.AddSheet(flavour == "basic" ? Basic() : LTspice()),
            Profiles = [profile],
        };
        var file = Path.Combine(_folder, "rc.mproj");
        DocumentSession.New(project).Save(file);
        var written = Snapshot();

        // Reopened and saved again, every file is byte for byte the same.
        var (reopened, diagnostics) = DocumentSession.Open(file);
        Assert.Empty(diagnostics);
        reopened!.Save();
        Assert.Equal(written, Snapshot());

        // Without LTspice its basic parts still netlist (LTspicePrimitives), the same as melange-basic's.
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new LTspicePrimitives());
        var elaborated = new Elaborator(catalog).Elaborate(reopened.Schematic, reopened.Profiles[0], "RC low-pass");
        Assert.Empty(elaborated.Diagnostics);
        var netlist = new LTspiceDialect().Write(elaborated.Document).Text;
        var golden = File.ReadAllText(Path.Combine(RepositoryRoot(), "tests", "Melange.Netlist.Tests", "golden", "rc-lowpass-tran", "ltspice.net")).ReplaceLineEndings("\n");
        Assert.Equal(golden, netlist);
    }

    private SortedDictionary<string, byte[]> Snapshot() => new(
        Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(_folder, f), File.ReadAllBytes),
        StringComparer.Ordinal);

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Melange.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }
}
