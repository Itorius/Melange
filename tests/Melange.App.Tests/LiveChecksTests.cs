using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Melange.Analysis;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Controls.Schematic;
using Melange.Controls.Schematic.Tools;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Core.Units;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.App.Tests;

public sealed class LiveChecksTests
{
    private static ComponentInstance Part(string reference, string designator, int x, int y, string? value = null) =>
        new(ObjectId.NewId(), ComponentRef.Parse(reference), designator, new GridPoint(x, y))
        {
            Properties = value is null ? PropertyBag.Empty : PropertyBag.Create([("value", value)]),
        };

    private static Wire Wire(int x1, int y1, int x2, int y2) => new(ObjectId.NewId(), new GridPoint(x1, y1), new GridPoint(x2, y2));

    /// <summary>
    /// An RC low-pass built from LTspice's parts (V1, R1, C1) with a basic ground and an <c>out</c> label:
    /// V1 + (0,16) to R1 A (64,16); R1 B (64,96) to C1 A (128,96), labelled out; V1 - and C1 B to ground.
    /// </summary>
    private static List<SheetObject> LTspiceRc() =>
    [
        Part("ltspice:voltage", "V1", 0, 0, "1"),
        Part("ltspice:res", "R1", 48, 0, "1k"),
        Part("ltspice:cap", "C1", 112, 96, "1u"),
        Part("melange-basic:ground", "GND1", 0, 160),
        Wire(0, 16, 64, 16),
        Wire(64, 96, 128, 96),
        Wire(0, 96, 0, 160),
        Wire(0, 160, 128, 160),
        new NetLabel(ObjectId.NewId(), new GridPoint(96, 96), "out"),
    ];

    [Fact]
    public Task A_project_with_LTspice_parts_works_without_LTspice() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        await window.AddLibraryAsync(new LTspicePrimitives());
        window.Workbench.Show(WorkbenchIds.Problems);
        window.Settle();

        var editor = window.Editor;
        editor.Apply(new AddObjects(editor.Sheet!.Id, [.. LTspiceRc()]));
        window.Settle();

        // One problem per part without a symbol, and nothing else: the parts connect through their definitions' pins.
        var problems = window.Problems.Items;
        Assert.Equal(3, problems.Count);
        Assert.All(problems, p => Assert.Equal(DesignChecks.MissingSymbol, p.Code));
        Assert.Equal("0 errors, 3 warnings", window.Problems.Summary);

        // Placeholders take the size of their pins, so wires end on them.
        var canvas = window.Named<SchematicCanvas>("Canvas");
        var r1 = editor.Sheet!.Components.Single(c => c.Designator == "R1");
        var box = canvas.Index!.ShapeOf(r1.Id)!.Value.Bounds;
        Assert.True(box.Contains(new GridPoint(64, 16)) && box.Contains(new GridPoint(64, 96)));
        canvas.ZoomToFit();
        window.Settle();
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "ltspice-placeholders");
        }

        // The netlist still works.
        var profile = new SimulationProfile("Transient", new Tran(new Time(5e-3)));
        var elaborated = new Elaborator(editor.Library).Elaborate(editor.Session.Schematic, profile, "rc");
        Assert.False(elaborated.HasErrors, string.Join("\n", elaborated.Diagnostics.Select(d => d.Message)));
        var text = new LTspiceDialect().Write(elaborated.Document).Text;
        Assert.Contains("C1 out 0 1u", text, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^R1 \S+ out 1k", text);
        Assert.Matches(@"(?m)^V1 \S+ 0 1", text);
        window.Close();
    });

    [Fact]
    public Task The_pointer_on_a_problem_badge_or_marker_shows_what_is_wrong() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        var editor = window.Editor;
        var part = Part("melange-basic:resistor", "R7", 0, 0);
        editor.Apply(new AddObjects(editor.Sheet!.Id, [part, Wire(200, 0, 300, 0)]));
        window.Settle();
        var canvas = window.Named<SchematicCanvas>("Canvas");
        canvas.ZoomToFit();
        window.Settle();

        void PointAt(GridPoint sheet)
        {
            window.MouseMove(canvas.TransformToVisual(window)!.Value.Transform(canvas.View.ToScreen(sheet)));
            window.Settle();
        }

        var bounds = canvas.Index!.ShapeOf(part.Id)!.Value.Bounds;
        PointAt(new GridPoint(bounds.Max.X, bounds.Min.Y));
        Assert.True(ToolTip.GetIsOpen(canvas));
        Assert.Contains("R7 needs a value.", Assert.IsType<string>(ToolTip.GetTip(canvas)), StringComparison.Ordinal);

        PointAt(new GridPoint(300, 0));
        Assert.True(ToolTip.GetIsOpen(canvas));
        Assert.Equal("This wire end is not connected.", ToolTip.GetTip(canvas));

        // Not while placing a part: what is open closes, and nothing opens over the part, whose own pins are unconnected.
        canvas.Tool = new PlaceTool(part.Definition, "R", "Resistor");
        Assert.False(ToolTip.GetIsOpen(canvas));
        PointAt(new GridPoint(bounds.Max.X, bounds.Min.Y));
        Assert.False(ToolTip.GetIsOpen(canvas));
        PointAt(new GridPoint(400, 0));
        Assert.False(ToolTip.GetIsOpen(canvas));
        canvas.Tool = null;
        PointAt(new GridPoint(300, 0));
        Assert.True(ToolTip.GetIsOpen(canvas));

        PointAt(new GridPoint(250, 0));
        Assert.False(ToolTip.GetIsOpen(canvas));
        Assert.Null(ToolTip.GetTip(canvas));
        window.Close();
    });

    [Fact]
    public Task Choosing_a_problem_selects_and_reveals_its_part() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        window.Workbench.Show(WorkbenchIds.Problems);
        window.Settle();

        var editor = window.Editor;
        var far = Part("melange-basic:resistor", "R7", 4000, 4000);
        editor.Apply(new AddObjects(editor.Sheet!.Id, [far]));
        window.Settle();

        var list = window.Named<ListBox>("ProblemList");
        var missing = window.Problems.Items.First(p => p.Code == DesignChecks.MissingValue);
        Assert.Equal("R7 needs a value.", missing.Message);
        list.SelectedItem = missing;
        window.Settle();

        Assert.Equal([far.Id], editor.Selection);
        var canvas = window.Named<SchematicCanvas>("Canvas");
        Assert.True(canvas.View.Visible(canvas.Bounds.Size).Contains(far.Position));
        window.Close();
    });

    [Fact]
    public Task Selecting_a_wire_highlights_its_net_and_names_it() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        window.Settle();

        var editor = window.Editor;
        var objects = LTspiceRc();
        editor.Apply(new AddObjects(editor.Sheet!.Id, [.. objects.Select(o => o is ComponentInstance c ? c with { Definition = Basic(c.Definition) } : o)]));
        var outWire = objects.OfType<Wire>().Single(w => w.A == new GridPoint(64, 96));
        var label = objects.OfType<NetLabel>().Single();

        editor.Selection = new HashSet<ObjectId> { outWire.Id };
        window.Settle();

        Assert.Equal("out", editor.NetName);
        Assert.Contains(outWire.Id, editor.HighlightedNet);
        Assert.Contains(label.Id, editor.HighlightedNet);
        var canvas = window.Named<SchematicCanvas>("Canvas");
        Assert.Same(editor.HighlightedNet, canvas.Highlight);
        Assert.Equal("Net out", window.Named<TextBlock>("NetText").Text);

        editor.Selection = new HashSet<ObjectId>();
        Assert.Empty(editor.HighlightedNet);
        Assert.Null(editor.NetName);
        window.Close();
    });

    [Fact]
    public void Problems_list_errors_first_and_update_with_each_edit()
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        var problems = new ProblemsViewModel(editor);
        Assert.Equal("No problems", problems.Summary);
        Assert.True(problems.IsEmpty);

        editor.Apply(new AddObjects(editor.Sheet!.Id, [Part("melange-basic:resistor", "R1", 0, 0, "1k")]));

        Assert.False(problems.IsEmpty);
        Assert.True(problems.Items[0].IsError);
        Assert.Equal(DesignChecks.NoGround, problems.Items[0].Code);
        Assert.Equal(2, problems.Items.Count(p => p.Code == DesignChecks.UnconnectedPin));

        editor.Undo();
        Assert.Equal("No problems", problems.Summary);
    }

    private static ComponentRef Basic(ComponentRef reference) => reference.Source == "ltspice"
        ? ComponentRef.Parse("melange-basic:" + reference.Name switch { "res" => "resistor", "cap" => "capacitor", var name => name })
        : reference;
}
