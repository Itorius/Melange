using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.App.Commands;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.IO;
using Melange.Library.Basic;
using Melange.Library.Sources;
using Melange.Schematic;
using Melange.Schematic.Editing;
using Melange.Simulators.LTspice.Library;

namespace Melange.App.Tests;

public sealed class InspectorTests
{
    private static (SchematicEditorViewModel Editor, InspectorViewModel Inspector, ComponentInstance Part) WithPart(string kind, params (string, string)[] properties)
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse($"melange-basic:{kind}"), kind == "diode" ? "D1" : "R1", GridPoint.Origin)
        {
            Properties = PropertyBag.Create(properties),
        };
        editor.Apply(new AddObjects(editor.Sheet!.Id, [part]));
        var inspector = new InspectorViewModel(editor);
        editor.Selection = new HashSet<ObjectId> { part.Id };
        return (editor, inspector, part);
    }

    [Fact]
    public Task A_rename_can_leave_what_uses_the_name_alone() => Headless.RunAsync(() =>
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        ComponentInstance R(string name, int x) => new(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), name, new GridPoint(x, 0)) { Properties = PropertyBag.Create(("value", "1k")) };
        var (r1, r2) = (R("R1", 0), R("R2", 200));
        var label = new NetLabel(ObjectId.NewId(), GridPoint.Origin, "out");
        editor.Apply(new AddObjects(editor.Sheet!.Id, [r1, r2, label]));
        editor.Session.SetExpressions([new NamedExpression("p", "V(out)*I(R1)*I(R2)")]);
        string Formula() => editor.Session.Project.Expressions.Single().Formula;
        var inspector = new InspectorViewModel(editor);
        var pane = new InspectorPane { DataContext = inspector };
        var outside = new Button { Content = "x" };
        var window = new Window { Content = new StackPanel { Children = { pane, outside } }, Width = 300, Height = 600 };
        window.Show();

        // The option can still be changed after typing: the name is applied when both are left.
        editor.Selection = new HashSet<ObjectId> { label.Id };
        window.UpdateLayout();
        pane.FocusFirstField();
        window.TypeKeys("vout");
        var uses = pane.FindControl<CheckBox>("LabelUsesBox")!;
        Assert.True(uses.IsChecked);
        uses.Focus();
        Assert.Equal("out", editor.Sheet!.Get<NetLabel>(label.Id).Name);
        uses.IsChecked = false;
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "inspector-label-uses");
        outside.Focus();
        Assert.Equal("vout", editor.Sheet!.Get<NetLabel>(label.Id).Name);
        Assert.Equal("V(out)*I(R1)*I(R2)", Formula());

        // On again for a part.
        editor.Selection = new HashSet<ObjectId> { r1.Id };
        window.UpdateLayout();
        Assert.True(pane.FindControl<CheckBox>("DesignatorUsesBox")!.IsChecked);
        inspector.Designator = "Ra";
        inspector.CommitDesignator();
        Assert.Equal("V(out)*I(Ra)*I(R2)", Formula());
        inspector.UpdatesUses = false;
        inspector.Designator = "Rb";
        inspector.CommitDesignator();
        Assert.Equal("Rb", editor.Sheet!.Get<ComponentInstance>(r1.Id).Designator);
        Assert.Equal("V(out)*I(Ra)*I(R2)", Formula());
        Assert.False(inspector.UpdatesUses);
        editor.Selection = new HashSet<ObjectId> { r2.Id };
        Assert.True(inspector.UpdatesUses);
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "inspector-part-uses");
        window.Close();
    });

    [Fact]
    public Task Other_labels_of_a_net_are_renamed_too_unless_told_not_to() => Headless.RunAsync(() =>
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        var label = new NetLabel(ObjectId.NewId(), GridPoint.Origin, "out");
        var other = new NetLabel(ObjectId.NewId(), new GridPoint(64, 0), "OUT");
        var port = new Port(ObjectId.NewId(), new GridPoint(128, 0), "out", PortDirection.Output);
        var alone = new NetLabel(ObjectId.NewId(), new GridPoint(256, 0), "in");
        editor.Apply(new AddObjects(editor.Sheet!.Id, [label, other, port, alone]));
        var inspector = new InspectorViewModel(editor);
        var pane = new InspectorPane { DataContext = inspector };
        var window = new Window { Content = pane, Width = 300, Height = 500 };
        window.Show();
        string[] Names() => [editor.Sheet!.Get<NetLabel>(label.Id).Name, editor.Sheet.Get<NetLabel>(other.Id).Name, editor.Sheet.Get<Port>(port.Id).Name, editor.Sheet.Get<NetLabel>(alone.Id).Name];

        editor.Selection = new HashSet<ObjectId> { alone.Id };
        window.UpdateLayout();
        var box = pane.FindControl<CheckBox>("LabelOthersBox")!;
        Assert.False(box.IsVisible);

        editor.Selection = new HashSet<ObjectId> { label.Id };
        window.UpdateLayout();
        Assert.True(box.IsVisible);
        Assert.Equal("Also rename the 2 others called out", box.Content);
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "inspector-label-others");
        inspector.LabelName = "vout";
        inspector.CommitLabelName();
        Assert.Equal(["vout", "vout", "vout", "in"], Names());
        Assert.Equal("Rename net to vout", editor.Session.UndoLabel);

        box.IsChecked = false;
        inspector.LabelName = "only";
        inspector.CommitLabelName();
        Assert.Equal(["only", "vout", "vout", "in"], Names());
        Assert.False(inspector.HasOthers);

        // The box is on again for the next one; a port has it too.
        editor.Selection = new HashSet<ObjectId> { port.Id };
        window.UpdateLayout();
        Assert.True(pane.FindControl<CheckBox>("PortOthersBox")!.IsChecked);
        Assert.Equal("Also rename the other vout", inspector.OthersText);
        inspector.PortName = "y";
        inspector.CommitPortName();
        Assert.Equal(["only", "y", "y", "in"], Names());
        window.Close();
    });

    [Fact]
    public Task A_net_label_is_renamed_turned_and_moved_on_its_anchor() => Headless.RunAsync(() =>
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        var label = new NetLabel(ObjectId.NewId(), GridPoint.Origin, "out");
        var other = new NetLabel(ObjectId.NewId(), new GridPoint(64, 0), "in") { Origin = LabelOrigin.TopRight, Vertical = true };
        editor.Apply(new AddObjects(editor.Sheet!.Id, [label, other]));
        var inspector = new InspectorViewModel(editor);
        var pane = new InspectorPane { DataContext = inspector };
        var window = new Window { Content = pane, Width = 300, Height = 500 };
        window.Show();
        NetLabel Now() => editor.Sheet!.Get<NetLabel>(label.Id);

        editor.Selection = new HashSet<ObjectId> { label.Id };
        Assert.True(inspector.HasLabel);
        Assert.False(inspector.HasNothing);
        window.UpdateLayout();
        pane.FocusFirstField();
        window.TypeKeys("vout");
        Assert.Equal("out", Now().Name);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal("vout", Now().Name);

        pane.FindControl<ComboBox>("LabelRotationBox")!.SelectedIndex = 1;
        pane.FindControl<ComboBox>("LabelOriginBox")!.SelectedIndex = InspectorViewModel.LabelOrigins.ToList().IndexOf("Middle right");
        Assert.Equal(label with { Name = "vout", Vertical = true, Origin = LabelOrigin.MiddleRight }, Now());
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "inspector-label");
        }

        inspector.LabelName = "a b";
        inspector.CommitLabelName();
        Assert.Equal("vout", inspector.LabelName);

        // Showing another label changes neither.
        var before = editor.Sheet;
        editor.Selection = new HashSet<ObjectId> { other.Id };
        Assert.Equal(("in", 1, (int)LabelOrigin.TopRight), (inspector.LabelName, inspector.LabelRotationIndex, inspector.LabelOriginIndex));
        editor.Selection = new HashSet<ObjectId> { label.Id };
        editor.Selection = new HashSet<ObjectId>();
        Assert.Same(before, editor.Sheet);

        editor.Undo();
        editor.Undo();
        editor.Undo();
        Assert.Equal(label, Now());
        window.Close();
    });

    [Theory]
    [InlineData("1M", "= 1 MΩ")]
    [InlineData("1m", "= 1 mΩ")]
    [InlineData("1Meg", "= 1 MΩ")]
    [InlineData("4k7", "= 4.7 kΩ")]
    [InlineData("{Rload*2}", "Expression")]
    public void Typed_values_show_how_they_read(string typed, string shown)
    {
        var (text, error) = ParameterRowViewModel.Interpret(BasicLibrary.Resistor.FindParameter("value")!, typed);

        Assert.Equal(shown, text);
        Assert.False(error);
    }

    [Fact]
    public void A_part_with_a_prefix_of_its_own_shows_it_and_equations_are_fine()
    {
        var catalog = LibraryCatalog.CreateBasic();
        catalog.Add(new LTspicePrimitives());
        var editor = new SchematicEditorViewModel(catalog);
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("ltspice:nmos"), "M1", GridPoint.Origin) { Properties = PropertyBag.Create([("value", "MYFET"), ("prefix", "X")]) };
        var plain = part with { Id = ObjectId.NewId(), Designator = "M2", Properties = PropertyBag.Create([("value", "MYFET")]) };
        editor.Apply(new AddObjects(editor.Sheet!.Id, [part, plain]));
        var inspector = new InspectorViewModel(editor);

        editor.Selection = new HashSet<ObjectId> { plain.Id };
        Assert.DoesNotContain(inspector.Parameters, p => p.Name == "prefix");
        editor.Selection = new HashSet<ObjectId> { part.Id };
        Assert.Equal("X", inspector.Parameters.Single(p => p.Name == "prefix").Text);
        Assert.Contains(inspector.Parameters, p => p.Name == "modelfile"); // it is a subcircuit now

        var row = inspector.Parameters.Single(p => p.Name == "prefix");
        row.Text = "";
        row.Commit();
        Assert.False(editor.Sheet!.Get<ComponentInstance>(part.Id).Properties.ContainsKey("prefix"));

        Assert.Equal(("Equation", false), ParameterRowViewModel.Interpret(catalog.Find("ltspice:res")!.FindParameter("value")!, "R=V(a)*2"));
    }

    [Fact]
    public void A_bad_value_is_flagged_and_mega_is_written_as_meg()
    {
        Assert.True(ParameterRowViewModel.Interpret(BasicLibrary.Resistor.FindParameter("value")!, "abc").Error);
        Assert.Equal(("Required", true), ParameterRowViewModel.Interpret(BasicLibrary.Resistor.FindParameter("value")!, ""));

        var line = BasicLibrary.Resistor.Render(ObjectId.NewId(), "R1", ["a", "b"], new Dictionary<string, string> { ["value"] = "1M" });
        Assert.Equal("R1 a b 1meg", line.Text);
    }

    [Fact]
    public void The_selected_part_shows_and_a_change_is_one_named_step()
    {
        var (editor, inspector, part) = WithPart("resistor", ("value", "1k"));

        Assert.True(inspector.HasComponent);
        Assert.Equal("R1", inspector.Designator);
        var value = inspector.Parameters.Single(p => p.Name == "value");
        Assert.Equal("1k", value.Text);

        value.Text = "2M";
        Assert.Equal("= 2 MΩ", value.Interpreted);
        value.Commit();

        Assert.Equal("2M", editor.Sheet!.Get<ComponentInstance>(part.Id).Properties["value"]);
        Assert.Equal("Set resistance", editor.Session.UndoLabel);

        inspector.Designator = "Rload";
        inspector.CommitDesignator();
        Assert.Equal("Rload", editor.Sheet!.Get<ComponentInstance>(part.Id).Designator);
        Assert.Equal("Rename to Rload", editor.Session.UndoLabel);
    }

    [Fact]
    public void Several_or_no_objects_show_a_summary()
    {
        var (editor, inspector, part) = WithPart("resistor");
        var wire = new Wire(ObjectId.NewId(), new GridPoint(0, 64), new GridPoint(64, 64));
        editor.Apply(new AddObjects(editor.Sheet!.Id, [wire]));

        editor.Selection = new HashSet<ObjectId> { part.Id, wire.Id };
        Assert.False(inspector.HasComponent);
        Assert.Equal("2 items selected", inspector.Summary);

        editor.Selection = new HashSet<ObjectId>();
        Assert.Equal("Nothing selected", inspector.Summary);
    }

    [Fact]
    public Task Inductors_are_coupled_in_the_inspector() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        var editor = window.Editor;
        ComponentInstance L(string name, int x, string value) =>
            new(ObjectId.NewId(), ComponentRef.Parse("melange-basic:inductor"), name, new GridPoint(x, 0)) { Properties = PropertyBag.Create(("value", value)) };
        var (l1, l2) = (L("L1", 0, "1m"), L("L2", 96, "{4*L}"));
        editor.Apply(new AddObjects(editor.Sheet!.Id, [l1]));
        editor.Apply(new SetSheetParameter(editor.Sheet.Id, null, new SheetParameter("L", "1m")));
        editor.Selection = new HashSet<ObjectId> { l1.Id };
        window.Commands.Execute(AppCommands.Inspect);
        window.Settle();
        var pane = window.GetVisualDescendants().OfType<InspectorPane>().Single();
        var inspector = (InspectorViewModel)pane.DataContext!;
        Assert.True(inspector.HasCouplings);
        Assert.False(inspector.CanCouple);

        // With one other inductor there is nothing to choose.
        editor.Apply(new AddObjects(editor.Sheet.Id, [l2]));
        inspector.AddCouplingCommand.Execute(null);
        window.Settle();
        Assert.Equal([l1.Id, l2.Id], Assert.Single(editor.Sheet.Couplings).Inductors);
        var row = Assert.Single(inspector.Couplings);
        Assert.Equal(("L1, L2", "1", "M = 2 mH"), (row.Inductors, row.Coefficient, row.Interpreted));
        Assert.False(inspector.CanCouple);

        var field = pane.GetVisualDescendants().OfType<TextBox>().Single(b => b.Classes.Contains("couplingCoefficient") && b.IsEffectivelyVisible);
        field.Focus();
        field.SelectAll();
        window.KeyTextInput("0.5");
        Assert.Equal("M = 1 mH", row.Interpreted);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.Settle();
        Assert.Equal("0.5", editor.Sheet.Couplings[0].Coefficient);
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "inspector-coupling");

        // Renaming shows at once, and a third inductor can be typed.
        editor.Apply(new SetDesignator(editor.Sheet.Id, l2.Id, "Lsec"));
        Assert.Equal("L1, Lsec", row.Inductors);
        var l3 = L("L3", 192, "9m");
        editor.Apply(new AddObjects(editor.Sheet.Id, [l3]));
        row.Inductors = "L1, Lsec, L7";
        row.Commit();
        Assert.True(row.HasError);
        row.Inductors = "L1 Lsec l3";
        row.Commit();
        Assert.Equal(3, editor.Sheet.Couplings[0].Inductors.Length);
        Assert.Equal("M(L1, Lsec) = 1 mH\nM(L1, L3) = 1.5 mH\nM(Lsec, L3) = 3 mH", row.Interpreted);

        // Several selected inductors, and the sheet, show it too.
        editor.Selection = new HashSet<ObjectId> { l2.Id, l3.Id };
        window.Settle();
        Assert.True(inspector.HasSeveralInductors && inspector.HasCouplings && !inspector.HasSummary && !inspector.CanCouple);
        Assert.Single(inspector.Couplings);
        editor.Selection = new HashSet<ObjectId>();
        Assert.True(inspector.HasCouplings);
        Assert.Single(inspector.Couplings).DeleteCommand.Execute(null);
        Assert.Empty(editor.Sheet.Couplings);
        Assert.False(inspector.HasCouplings);

        // With more to choose from, the others are typed.
        editor.Selection = new HashSet<ObjectId> { l1.Id };
        inspector.AddCouplingCommand.Execute(null);
        row = Assert.Single(inspector.Couplings);
        Assert.False(row.HasError);
        row.Commit();
        Assert.Empty(editor.Sheet.Couplings);
        row.Inductors += "L3";
        row.Commit();
        Assert.Equal([l1.Id, l3.Id], Assert.Single(editor.Sheet.Couplings).Inductors);
        Assert.False(Assert.Single(inspector.Couplings).IsNew);
        window.Close();
    });

    [Fact]
    public void The_model_picker_offers_sheet_models_then_the_default_then_libraries()
    {
        var editor = new SchematicEditorViewModel(LibraryCatalog.CreateBasic());
        editor.Apply(new AddObjects(editor.Sheet!.Id, [new Directive(ObjectId.NewId(), new GridPoint(0, 300), ".model 1N4148 D(Is=2.52n)\n.model 2N3904 NPN(Bf=300)")]));
        var inspector = new InspectorViewModel(editor, type => type == "D" ? ["1N914", "1N4148"] : []);
        var diode = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:diode"), "D1", GridPoint.Origin);
        editor.Apply(new AddObjects(editor.Sheet!.Id, [diode]));

        editor.Selection = new HashSet<ObjectId> { diode.Id };

        var model = inspector.Parameters.Single(p => p.IsModel);
        Assert.Equal(["1N4148", "D", "1N914"], model.ModelChoices);
        Assert.Equal("Default: D", model.Interpreted);
        Assert.Empty(inspector.ModelsFor(ComponentRef.Parse("melange-basic:resistor")));
    }

    [Fact]
    public Task Parasitics_are_under_a_heading_with_names_in_words() => Headless.RunAsync(() =>
    {
        var (editor, inspector, part) = WithPart("capacitor", ("value", "1u"));
        var row = inspector.Parameters.Single(p => p.Name == "rser");
        row.Text = "10m";
        row.Commit();
        Assert.Equal("10m", editor.Sheet!.Get<ComponentInstance>(part.Id).Properties["rser"]);
        Assert.Equal(["Capacitance (F)", "Initial voltage (V)", "Tolerance (%)", "Series resistance (Ω)", "Series inductance (H)", "Parallel resistance (Ω)", "Parallel capacitance (F)"], inspector.Parameters.Select(p => p.Label));

        Assert.Equal(["value", "ic", "tol", "rser", "lser", "rpar", "cpar"], inspector.Parameters.Select(p => p.Name));
        Assert.Equal("rser", Assert.Single(inspector.Parameters, p => p.Heading == "Parasitics").Name);
        Assert.All(inspector.Parameters.Where(p => p.Name != "rser"), p => Assert.Null(p.Heading));

        var window = new Window { Content = new InspectorPane { DataContext = inspector }, Width = 300, Height = 620 };
        window.Show();
        Screenshots.Save((WriteableBitmap)window.CaptureRenderedFrame()!, "inspector-parasitics");
    });

    [Fact]
    public Task E_focuses_the_inspector_and_enter_applies() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        var editor = window.Editor;
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:capacitor"), "C1", GridPoint.Origin)
        {
            Properties = PropertyBag.Create(("value", "1u")),
        };
        editor.Apply(new AddObjects(editor.Sheet!.Id, [part]));
        editor.Selection = new HashSet<ObjectId> { part.Id };
        window.Settle();

        Assert.True(window.Commands.Execute(AppCommands.Inspect));
        window.Settle();
        Assert.True(window.Workbench.IsVisible(WorkbenchIds.Inspector));
        var pane = window.GetVisualDescendants().OfType<InspectorPane>().FirstOrDefault();
        Assert.NotNull(pane);
        Assert.True(pane.IsEffectivelyVisible, "pane visible");
        var field = Assert.IsType<TextBox>(TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement());
        Assert.Equal("1u", field.Text);

        window.KeyTextInput("10n");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.Settle();

        Assert.Equal("10n", editor.Sheet!.Get<ComponentInstance>(part.Id).Properties["value"]);
        Assert.Equal("Set capacitance", editor.Session.UndoLabel);
        window.Close();
    });
}
