using Melange.Analysis;
using Melange.Application;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.IO;
using Melange.Schematic;

namespace Melange.Testing;

internal static class RcProject
{
    /// <summary>V1 in-0, R1 in-out, C1 out-0, with a transient profile; saved into <paramref name="folder"/>.</summary>
    public static (DocumentSession Session, ComponentInstance R1) Create(string folder)
    {
        static ComponentInstance Part(string kind, string designator, int x, int y, params (string, string)[] properties) =>
            new(ObjectId.NewId(), ComponentRef.Parse($"melange-basic:{kind}"), designator, new GridPoint(x, y)) { Properties = PropertyBag.Create(properties) };

        var r1 = Part("resistor", "R1", 100, 0, ("value", "1k"));
        var sheet = new Sheet(ObjectId.NewId(), "Main").With(
        [
            Part("voltage", "V1", 0, 0, ("value", "PULSE(0 1 0 1n 1n 5m 10m)")),
            r1,
            Part("capacitor", "C1", 200, 64, ("value", "1u")),
            Part("ground", "G1", 0, 64),
            Part("ground", "G2", 200, 128),
            new Wire(ObjectId.NewId(), new GridPoint(0, 0), new GridPoint(100, 0)),
            new Wire(ObjectId.NewId(), new GridPoint(100, 64), new GridPoint(200, 64)),
            new NetLabel(ObjectId.NewId(), new GridPoint(200, 64), "out"),
        ]);

        var project = new Project("rc")
        {
            Schematic = SchematicDocument.Empty.AddSheet(sheet),
            Profiles = [new SimulationProfile("Transient", new Tran(new Time(5e-3)))],
        };

        var session = DocumentSession.New(project);
        session.Save(Path.Combine(folder, "rc.mproj"));
        return (session, r1);
    }
}
