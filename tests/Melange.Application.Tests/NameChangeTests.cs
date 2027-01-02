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
public sealed class NameChangeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-tests", Guid.NewGuid().ToString("N"));
    private readonly DocumentSession _session;
    private readonly ComponentInstance _r1;

    [Fact]
    public void The_name_of_a_bus_follows_when_its_nets_do()
    {
        ComponentInstance Resistor(string name, int x) => new(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), name, new GridPoint(x, 0)) { Properties = PropertyBag.Create(("value", "1k")) };
        _session.Execute(new AddObjects(Main.Id, [Resistor("R8", 800), Resistor("R9", 900), new Wire(ObjectId.NewId(), new GridPoint(800, 400), new GridPoint(900, 400))]));
        Add("D[1]", 800, 0);
        Add("D[0]", 900, 0);
        var bus = Add("D[1:0]", 800, 400);
        _session.SetExpressions([new NamedExpression("x", "hex(D(D[1:0]), logic(V(D[0]), 2.5), D(D[2:0]))")]);

        Rename("Q[1:0]", label: bus);
        Assert.Equal("hex(D(Q[1:0]), logic(V(Q[0]), 2.5), D(D[2:0]))", _session.Project.Expressions.Single().Formula);
    }

    public NameChangeTests() => (_session, _r1) = RcProject.Create(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Sheet Main => _session.Schematic.Sheets[0];

    private NetLabel Out => Main.Labels.First(l => l.Name.EndsWith("out", StringComparison.Ordinal));

    private void Rename(string name, bool everywhere = true, NetLabel? label = null, Sheet? sheet = null) => _session.Execute(
        NameChange.For(new RenameNet((sheet ?? Main).Id, (label ?? Out).Id, name, everywhere), _session.Schematic, LibraryCatalog.CreateBasic(), new LTspiceDialect()));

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

    private void RenamePart(string from, string to) => _session.Execute(NameChange.For(
        new SetDesignator(Main.Id, Main.Components.Single(c => c.Designator == from).Id, to), _session.Schematic, LibraryCatalog.CreateBasic(), new LTspiceDialect()));

    [Fact]
    public void A_part_takes_what_refers_to_it_along()
    {
        _session.Execute(new AddObjects(Main.Id,
        [
            new Directive(ObjectId.NewId(), new GridPoint(0, 300), ".dc V1 0 1 0.1\n.step V1 1 2 1\n.step param V1 1 2 1\n.tf V(out) V1\n.meas x MAX I(V1)\nF1 a b V1 2\n* V1"),
            new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:voltage"), "V9", new GridPoint(600, 0)) { Properties = PropertyBag.Create(("value", "V=I(V1)*I(V11)")) },
        ]));
        var crossing = new Crossing("I(v1)", 1);
        _session.Execute(new UpdateProfile("Transient", new SimulationProfile("Transient", new DcSweep("V1", 0, 1, 0.1))
        {
            Sweeps = [ParameterSweep.List(SweepTargetKind.Source, "v1", [1, 2]), ParameterSweep.List(SweepTargetKind.Parameter, "V1", [1, 2])],
            Measurements = [new RangeMeasurement("a", RangeStatistic.Max, "I(V1)"), new IntervalMeasurement("b", crossing, crossing)],
            Saves = ["I(V1)", "V(out)"],
        }));
        _session.Execute(new AddProfile(new SimulationProfile("Noise", new Noise("V(out)", "V1", AcSweepType.Decade, 10, new Frequency(1), new Frequency(1e3)))
        {
            Measurements = [new RangeMeasurement("n", RangeStatistic.Integral, "V(V1)")],
        }));
        _session.Execute(new AddProfile(new SimulationProfile("Gain", new TransferFunction("I(V1)", "V1"))));
        _session.SetExpressions([new NamedExpression("p", "V(in)*I(V1)")]);
        _session.SetPlotLayout("Transient", new PlotLayout(null, ["I(V1)"]));
        _session.SetPlotLayout("Noise", new PlotLayout(null, ["V(v1)", "V(V1.shot)"]));
        var before = _session.Project;

        RenamePart("V1", "Vin");

        var sweep = _session.Profiles[0];
        Assert.Equal("Vin", ((DcSweep)sweep.Analysis).Source);
        Assert.Equal(["Vin", "V1"], sweep.Sweeps.Select(s => s.Target));
        Assert.Equal([new RangeMeasurement("a", RangeStatistic.Max, "I(Vin)"), new IntervalMeasurement("b", crossing with { Vector = "I(Vin)" }, crossing with { Vector = "I(Vin)" })], sweep.Measurements.AsEnumerable());
        Assert.Equal(["I(Vin)", "V(out)"], sweep.Saves);
        var noise = _session.Profiles[1];
        Assert.Equal(("V(out)", "Vin"), (((Noise)noise.Analysis).Output, ((Noise)noise.Analysis).Source));
        Assert.Equal(new TransferFunction("I(Vin)", "Vin"), _session.Profiles[2].Analysis);
        Assert.Equal("V(Vin)", ((RangeMeasurement)noise.Measurements[0]).Vector);
        Assert.Equal(".dc Vin 0 1 0.1\n.step Vin 1 2 1\n.step param V1 1 2 1\n.tf V(out) Vin\n.meas x MAX I(Vin)\nF1 a b Vin 2\n* V1", Text());
        Assert.Equal("V=I(Vin)*I(V11)", Main.Components.Single(c => c.Designator == "V9").Properties["value"]);
        Assert.Equal("V(in)*I(Vin)", _session.Project.Expressions.Single().Formula);
        Assert.Equal(["I(Vin)"], _session.PlotLayoutOf("Transient")!.Vectors);
        Assert.Equal(["V(Vin)", "V(Vin.shot)"], _session.PlotLayoutOf("Noise")!.Vectors);

        Assert.True(_session.Undo());
        Assert.Equal(before.Schematic, _session.Schematic);
        Assert.Equal(before.Profiles, _session.Profiles);
        Assert.Equal(before.Expressions, _session.Project.Expressions);
        Assert.Equal(["V(v1)", "V(V1.shot)"], _session.PlotLayoutOf("Noise")!.Vectors);
    }

    [Fact]
    public void A_net_with_the_same_name_as_a_part_is_not_renamed_with_it()
    {
        Rename("r1");
        _session.SetExpressions([new NamedExpression("p", "V(r1)*I(R1)")]);
        RenamePart("R1", "Rs");
        Assert.Equal("V(r1)*I(Rs)", _session.Project.Expressions.Single().Formula);
        Rename("load", label: Main.Labels.Single());
        Assert.Equal("V(load)*I(Rs)", _session.Project.Expressions.Single().Formula);

        // A name that needs the prefix in the netlist.
        RenamePart("Rs", "load");
        Assert.Equal("V(load)*I(load)", _session.Project.Expressions.Single().Formula);
        _session.Undo();
        Assert.Equal("V(load)*I(Rs)", _session.Project.Expressions.Single().Formula);
    }

    [Fact]
    public void Named_expressions_and_plots_follow_and_go_back()
    {
        var changes = new List<NamePairs>();
        _session.SetExpressions([new NamedExpression("gain", "V(out)/V(in)")]);
        _session.SetPlotLayout("Transient", new PlotLayout(null, ["V(out)", "I(R1)", "2*V(out)"]) { Expressions = ["2*V(out)"] });
        _session.Changed += (_, e) => changes.Add(e.Renamed);

        Rename("vout");
        Assert.Equal("V(vout)/V(in)", _session.Project.Expressions.Single().Formula);
        Assert.Equal(["V(vout)", "I(R1)", "2*V(vout)"], _session.PlotLayoutOf("Transient")!.Vectors);
        Assert.Equal(["2*V(vout)"], _session.PlotLayoutOf("Transient")!.Expressions);
        Assert.Equal("vout", Assert.Single(changes).Nets["out"]);

        // What was changed meanwhile stays, under the old name.
        _session.SetExpressions([new NamedExpression("half", "V(vout)/2")]);
        _session.Undo();
        Assert.Equal(new NamedExpression("half", "V(out)/2"), _session.Project.Expressions.Single());
        Assert.Equal(["V(out)", "I(R1)", "2*V(out)"], _session.PlotLayoutOf("Transient")!.Vectors);
        Assert.Equal("out", changes[^1].Nets["vout"]);

        _session.Redo();
        Assert.Equal("V(vout)/2", _session.Project.Expressions.Single().Formula);

        // Other steps do not touch the names.
        Add("in", 0, 0);
        _session.Undo();
        Assert.True(changes[^1].IsEmpty);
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
        // A block's name is part of the names in it.
        _session.SetExpressions([new NamedExpression("x", "V(X1:tap)*I(X1:R1)+Ix(X1:a)")]);
        RenamePart("X1", "Xdiv");
        Assert.Equal("V(Xdiv:tap)*I(Xdiv:R1)+Ix(Xdiv:a)", _session.Project.Expressions.Single().Formula);
        Assert.Equal(".ic V(mid)=1 V(Xdiv:tap)=2", Text());
        _session.Undo();

        Assert.Equal(["C9 tap 0 1n", ".meas tran x MAX V(X1:tap)"], _session.Schematic.GetSheet(inner.Id).Directives.OrderBy(d => d.Anchor.Y).Select(d => d.Text));
    }
}
