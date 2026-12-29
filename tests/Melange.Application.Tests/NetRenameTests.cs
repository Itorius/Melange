using System.Collections.Immutable;
using Melange.Analysis;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.IO;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulators.LTspice;

namespace Melange.Application.Tests;

/// <summary>A net gets another name, and so does everything that refers to it by name.</summary>
public sealed class NetRenameTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
    private readonly DocumentSession _session;
    private readonly ComponentInstance _r1;

    public NetRenameTests() => (_session, _r1) = RcProject.Create(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Sheet Main => _session.Schematic.Sheets[0];

    private NetLabel Out => Main.Labels.First(l => l.Name.EndsWith("out", StringComparison.Ordinal));

    private void Rename(string name, bool everywhere = true, NetLabel? label = null, Sheet? sheet = null) => _session.Execute(
        NetRename.For(new RenameNet((sheet ?? Main).Id, (label ?? Out).Id, name, everywhere), _session.Schematic, LibraryCatalog.CreateBasic(), new LTspiceDialect()));

    private NetLabel Add(string name, int x, int y)
    {
        var label = new NetLabel(ObjectId.NewId(), new GridPoint(x, y), name);
        _session.Execute(new AddObjects(Main.Id, [label]));
        return label;
    }

    private string Text() => Main.Directives.Single().Text;

    [Fact]
    public void Profiles_and_texts_follow_in_one_step()
    {
        var crossing = new Crossing("V(OUT)", 0.5);
        _session.Execute(new AddObjects(Main.Id,
        [
            new Directive(ObjectId.NewId(), new GridPoint(0, 300), "* out stays\n.ic V(out)=1 V(outer)=2\n.meas tran x FIND V(out, in) AT 1m\nR9 out 0 out\n.global out\nX2 a out out k=out\n.subckt out out\nR1 out 0 1\n.ends"),
            new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:voltage"), "V9", new GridPoint(600, 0)) { Properties = PropertyBag.Create(("value", "V=V(out)*2")) },
        ]));
        var tran = _session.Profiles[0];
        _session.UpsertProfile(tran with
        {
            Measurements =
            [
                new RangeMeasurement("a", RangeStatistic.Max, "V(out)"),
                new ValueAtMeasurement("b", "V(in,out)", 1e-3),
                new ValueWhenMeasurement("c", "I(R1)", crossing),
                new IntervalMeasurement("d", crossing, crossing with { Vector = "V(in)" }),
            ],
            Saves = ["V(out)", "I(R1)"],
        });
        _session.Execute(new AddProfile(new SimulationProfile("Noise", new Noise("V(out)", "V1", AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e3)))));
        var before = _session.Project;

        Rename("vout");

        Assert.Equal("Rename net to vout", _session.UndoLabel);
        Assert.Equal(
        [
            new RangeMeasurement("a", RangeStatistic.Max, "V(vout)"),
            new ValueAtMeasurement("b", "V(in,vout)", 1e-3),
            new ValueWhenMeasurement("c", "I(R1)", crossing with { Vector = "V(vout)" }),
            new IntervalMeasurement("d", crossing with { Vector = "V(vout)" }, crossing with { Vector = "V(in)" }),
        ], _session.Profiles[0].Measurements.AsEnumerable());
        Assert.Equal(["V(vout)", "I(R1)"], _session.Profiles[0].Saves);
        Assert.Equal("V(vout)", ((Noise)_session.Profiles[1].Analysis).Output);
        Assert.Equal("* out stays\n.ic V(vout)=1 V(outer)=2\n.meas tran x FIND V(vout, in) AT 1m\nR9 vout 0 out\n.global vout\nX2 a vout out k=out\n.subckt out out\nR1 out 0 1\n.ends", Text());
        Assert.Equal("V=V(vout)*2", Main.Components.Single(c => c.Designator == "V9").Properties["value"]);

        Assert.True(_session.Undo());
        Assert.Equal(before.Schematic, _session.Schematic);
        Assert.Equal(before.Profiles, _session.Profiles);
        Assert.True(_session.Redo());
        Assert.Equal("V(vout)", ((Noise)_session.Profiles[1].Analysis).Output);
    }

    [Fact]
    public void Named_expressions_and_plots_follow_and_go_back()
    {
        var changes = new List<ImmutableDictionary<string, string>>();
        _session.SetExpressions([new NamedExpression("gain", "V(out)/V(in)")]);
        _session.SetPlotLayout("Transient", new PlotLayout(null, ["V(out)", "I(R1)", "2*V(out)"]) { Expressions = ["2*V(out)"] });
        _session.Changed += (_, e) => changes.Add(e.RenamedNets);

        Rename("vout");
        Assert.Equal("V(vout)/V(in)", _session.Project.Expressions.Single().Formula);
        Assert.Equal(["V(vout)", "I(R1)", "2*V(vout)"], _session.PlotLayoutOf("Transient")!.Vectors);
        Assert.Equal(["2*V(vout)"], _session.PlotLayoutOf("Transient")!.Expressions);
        Assert.Equal("vout", Assert.Single(changes)["out"]);

        // What was changed meanwhile stays, under the old name.
        _session.SetExpressions([new NamedExpression("half", "V(vout)/2")]);
        _session.Undo();
        Assert.Equal(new NamedExpression("half", "V(out)/2"), _session.Project.Expressions.Single());
        Assert.Equal(["V(out)", "I(R1)", "2*V(out)"], _session.PlotLayoutOf("Transient")!.Vectors);
        Assert.Equal("out", changes[^1]["vout"]);

        _session.Redo();
        Assert.Equal("V(vout)/2", _session.Project.Expressions.Single().Formula);

        // Other steps do not touch the names.
        Add("in", 0, 0);
        _session.Undo();
        Assert.Empty(changes[^1]);
    }

    [Fact]
    public void Other_labels_of_the_net_can_come_along_or_keep_the_name()
    {
        var other = Add("OUT", 400, 0);
        _session.Execute(new AddObjects(Main.Id, [new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), "R2", new GridPoint(400, 0)) { Properties = PropertyBag.Create(("value", "1k")) }]));
        _session.SetExpressions([new NamedExpression("x", "V(out)")]);
        Assert.Equal([(Main.Id, other.Id)], RenameNet.Namesakes(_session.Schematic, Main.Id, Out.Id));

        // The other part is still called out, so that is what the expression goes on meaning.
        Rename("vout", everywhere: false);
        Assert.Equal("OUT", Main.Get<NetLabel>(other.Id).Name);
        Assert.Equal("V(out)", _session.Project.Expressions.Single().Formula);
        _session.Undo();

        Rename("vout");
        Assert.Equal(["vout", "vout"], Main.Labels.Select(l => l.Name));
        Assert.Equal("V(vout)", _session.Project.Expressions.Single().Formula);
        _session.Undo();
        Assert.Equal(["OUT", "out"], Main.Labels.Select(l => l.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Joining_two_nets_is_undone_exactly()
    {
        Add("in", 0, 0);
        _session.SetExpressions([new NamedExpression("gain", "V(out)/V(in)")]);
        _session.SetPlotLayout("Transient", new PlotLayout(null, ["V(out)", "V(in)"]));

        Rename("in");
        Assert.Equal("V(in)/V(in)", _session.Project.Expressions.Single().Formula);
        Assert.Equal(["V(in)"], _session.PlotLayoutOf("Transient")!.Vectors);

        _session.Undo();
        Assert.Equal("V(out)/V(in)", _session.Project.Expressions.Single().Formula);
        Assert.Equal(["V(out)", "V(in)"], _session.PlotLayoutOf("Transient")!.Vectors);
    }

    [Fact]
    public void A_name_that_is_not_the_nets_changes_nothing_else_and_a_bad_one_is_refused()
    {
        var second = Add("zz", 150, 64); // also on the net of out, which keeps its name
        _session.SetExpressions([new NamedExpression("x", "V(out)+V(zz)")]);
        Rename("yy", label: second);
        Assert.Equal("V(out)+V(zz)", _session.Project.Expressions.Single().Formula);
        Assert.Throws<EditException>(() => Rename("a b"));
        Assert.Equal("1k", Main.Get<ComponentInstance>(_r1.Id).Properties["value"]);
    }

    [Fact]
    public void Nets_in_blocks_are_known_by_their_path_outside_and_by_their_name_inside()
    {
        static ComponentInstance R(string name, int y) => new(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), name, new GridPoint(0, y)) { Properties = PropertyBag.Create(("value", "1k")) };
        var mid = new NetLabel(ObjectId.NewId(), new GridPoint(0, 64), "mid");
        var inner = new Sheet(ObjectId.NewId(), "Divider");
        _session.Execute(new AddSheet(inner));
        _session.Execute(new AddObjects(inner.Id,
        [
            R("R1", 0), R("R2", 64), mid,
            new Port(ObjectId.NewId(), new GridPoint(0, 0), "a", PortDirection.Input),
            new Port(ObjectId.NewId(), new GridPoint(0, 128), "b", PortDirection.Output),
            new Directive(ObjectId.NewId(), new GridPoint(0, 300), "C9 mid 0 1n"),
            new Directive(ObjectId.NewId(), new GridPoint(0, 400), ".meas tran x MAX V(x1:mid)"),
        ]));
        _session.Execute(new AddObjects(Main.Id,
        [
            new ComponentInstance(ObjectId.NewId(), ComponentRef.ForSheet(inner.Id), "X1", new GridPoint(400, 0)),
            new Directive(ObjectId.NewId(), new GridPoint(0, 400), ".ic V(mid)=1 V(x1:mid)=2"),
        ]));
        _session.SetExpressions([new NamedExpression("x", "V(X1:mid)-V(mid)")]);

        Rename("tap", label: mid, sheet: _session.Schematic.GetSheet(inner.Id));

        Assert.Equal("V(X1:tap)-V(mid)", _session.Project.Expressions.Single().Formula);
        Assert.Equal(".ic V(mid)=1 V(X1:tap)=2", Text());
        Assert.Equal(["C9 tap 0 1n", ".meas tran x MAX V(X1:tap)"], _session.Schematic.GetSheet(inner.Id).Directives.OrderBy(d => d.Anchor.Y).Select(d => d.Text));
    }
}
