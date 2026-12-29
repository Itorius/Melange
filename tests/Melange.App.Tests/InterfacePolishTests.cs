using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.Shell;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Melange.App.Tests;

/// <summary>Small things of the interface that were wrong once: what overlaps, is cut off, or takes the click of something else.</summary>
public sealed class InterfacePolishTests
{
    private static Rect BoundsIn(Visual control, Visual root) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(root)!.Value);

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public Task The_palette_is_in_the_centre_and_stays_there_while_it_is_filtered(double scale) => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1200, Height = 800 };
        window.SettingsPage.UiScale = scale;
        window.Show();
        window.PaletteViewModel.Open();
        var box = window.Named<CommandPalette>("Palette").FindControl<Border>("Box")!;
        window.Settle();
        var all = BoundsIn(box, window);

        Assert.Equal(600, all.Center.X, 1.0);
        Assert.Equal(400, all.Center.Y, 1.0);

        window.PaletteViewModel.Query = "cursors";
        window.Settle();
        Assert.Equal(all, BoundsIn(box, window));
        window.Close();
    });

    [Fact]
    public Task The_scroll_bar_stays_thin_and_clear_of_the_shortcuts() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1200, Height = 500 };
        window.Show();
        window.SheetViewModel.Open();
        window.Settle();
        var sheet = window.Named<ShortcutSheet>("Sheet");
        var bar = sheet.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && b.IsEffectivelyVisible);
        var barLeft = BoundsIn(bar, window).Left;
        var shortcuts = sheet.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("mono")).ToList();
        Assert.NotEmpty(shortcuts);
        Assert.All(shortcuts, t => Assert.True(BoundsIn(t, window).Right <= barLeft));

        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        Assert.Equal(3, thumb.GetVisualDescendants().OfType<Border>().Single().Bounds.Width);
        Assert.True(bar.Bounds.Width <= 10);
        Assert.All(bar.GetVisualDescendants().OfType<RepeatButton>(), b => Assert.True(b.Opacity == 0 || !b.IsVisible));
        window.Close();
    });

    [Fact]
    public Task A_scroll_bar_never_lies_over_the_list_it_scrolls() => Headless.RunAsync(() =>
    {
        var list = new ListBox { ItemsSource = Enumerable.Range(0, 100).ToList() };
        var text = new TextBox { AcceptsReturn = true, Text = string.Join('\n', Enumerable.Range(0, 100)) };
        var window = new Window { Width = 400, Height = 200, Content = new UniformGrid { Columns = 2, Children = { list, text } } };
        window.Show();
        window.Settle();

        foreach (var control in new Control[] { list, text })
        {
            var viewer = control.GetVisualDescendants().OfType<ScrollViewer>().Single();
            var bar = viewer.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.IsEffectivelyVisible);
            var content = viewer.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>().First();
            Assert.True(BoundsIn(content, window).Right <= BoundsIn(bar, window).Left);
        }

        window.Close();
    });

    [Theory]
    [InlineData(1.05)]
    [InlineData(1.1)]
    [InlineData(1.25)]
    [InlineData(1.45)]
    public void A_pane_is_drawn_on_whole_pixels_wherever_it_is(double scale)
    {
        for (var start = 100; start < 140; start++)
        {
            var (stretch, offset) = PixelSnap.Snap(start, 301, scale, 7);
            var near = 7 + ((start + offset) * scale);
            var far = near + (301 * stretch * scale);
            Assert.Equal(Math.Round(near), near, 6);
            Assert.Equal(Math.Round(far), far, 6);
            Assert.True(Math.Abs(offset * scale) <= 0.5);
        }
    }

    [Fact]
    public Task Panes_are_moved_onto_whole_pixels_only_when_the_size_needs_it() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1203, Height = 760 };
        window.Show();
        window.Settle();
        var panes = window.GetVisualDescendants().OfType<Control>().Where(PixelSnap.GetIsEnabled).ToList();
        Assert.NotEmpty(panes);
        Assert.All(panes, p => Assert.Null(p.RenderTransform));

        window.SettingsPage.UiScale = 1.15;
        window.Settle();
        Assert.All(panes.Where(p => p.IsEffectivelyVisible), p =>
        {
            var drawn = BoundsIn(p, window);
            Assert.Equal(Math.Round(drawn.Left), drawn.Left, 2);
            Assert.Equal(Math.Round(drawn.Right), drawn.Right, 2);
            Assert.Equal(Math.Round(drawn.Top), drawn.Top, 2);
        });
        window.Close();
    });

    [Fact]
    public Task The_view_menu_shows_the_frame_time() => Headless.RunAsync(() =>
    {
        var window = new MainWindow();
        using var services = App.ConfigureServices();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        window.Settle();
        var item = window.FindControl<MenuItem>("FrameTimeItem")!;

        // What a click on a check item does.
        item.SetCurrentValue(MenuItem.IsCheckedProperty, true);
        Assert.True(vm.ShowFrameTime);

        vm.ShowFrameTime = false;
        Assert.False(item.IsChecked);
        window.Close();
    });

    [Fact]
    public Task The_view_menu_changes_the_plot() => Headless.RunAsync(async () =>
    {
        var window = new MainWindow();
        using var services = App.ConfigureServices();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        window.Show();
        await vm.OpenAsync(Fixtures.LTspice("tran.raw"));
        await window.Results.SelectedPlot!.Loaded;
        window.Settle();

        window.FindControl<MenuItem>("CursorsItem")!.SetCurrentValue(MenuItem.IsCheckedProperty, true);
        Assert.True(window.Results.SelectedPlot.ShowCursors);
        window.FindControl<MenuItem>("SpectrumItem")!.SetCurrentValue(MenuItem.IsCheckedProperty, true);
        Assert.True(window.Results.SelectedPlot.IsSpectrum);
        window.Close();
    });

    [Theory]
    [InlineData(3)]
    [InlineData(42)]
    [InlineData(120)]
    public Task The_unread_count_is_not_cut_off(int count) => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1200, Height = 760 };
        using var services = App.ConfigureServices();
        var vm = new MainWindowViewModel(services.GetRequiredService<SimulatorRegistry>(), new StorageFileDialogs(window));
        window.DataContext = vm;
        for (var i = 0; i < count; i++)
        {
            vm.Notifications.Success($"Note {i}");
        }

        window.Show();
        window.Settle();
        var badge = BoundsIn(window.Named<Border>("UnreadBadge"), window);
        var number = window.Named<Border>("UnreadBadge").GetVisualDescendants().OfType<TextBlock>().Single();
        Assert.Equal(count > 99 ? "99+" : $"{count}", number.Text);
        Assert.True(number.TextLayout.WidthIncludingTrailingWhitespace <= number.Bounds.Width + 0.5);
        Assert.True(number.Bounds.Width <= badge.Width);
        Assert.True(BoundsIn(window.Named<Button>("NotificationsButton"), window).Contains(badge));
        Assert.True(BoundsIn(window.Named<Border>("StatusBar"), window).Contains(badge));

        using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
        Screenshots.Save(frame, $"unread-{count}");
        window.Close();
    });

    [Fact]
    public Task A_tooltip_does_not_take_clicks() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.Show();
        window.Settle();
        var bell = window.Named<Button>("NotificationsButton");

        ToolTip.SetIsOpen(bell, true);
        window.Settle();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.Settle();

        // The tooltip that is open is kept in an attached property that isn't public.
        var opened = AvaloniaPropertyRegistry.Instance.GetRegisteredAttached(typeof(Button)).Select(bell.GetValue).OfType<ToolTip>().Single();
        var popup = Assert.IsType<Popup>(opened.Parent);
        Assert.True(popup.IsOpen);
        Assert.False(popup.IsHitTestVisible);
        Assert.Equal(PlacementMode.Bottom, ToolTip.GetPlacement(bell));
        window.Close();
    });

    [Fact]
    public Task A_field_without_a_hint_has_no_tooltip() => Headless.RunAsync(() =>
    {
        var plain = new FieldView { DataContext = new FieldViewModel("name", "Name", FieldKind.Text, "Transient") };
        var hinted = new FieldView { DataContext = new FieldViewModel("stop", "Stop time", FieldKind.Text, hint: "When to stop") };
        var window = new Window { Width = 300, Height = 200, Content = new StackPanel { Children = { plain, hinted } } };
        window.Show();
        window.Settle();

        ToolTip.SetIsOpen((Control)plain.Content!, true);
        Assert.False(ToolTip.GetIsOpen((Control)plain.Content!));
        ToolTip.SetIsOpen((Control)hinted.Content!, true);
        Assert.True(ToolTip.GetIsOpen((Control)hinted.Content!));
        window.Close();
    });

    [Fact]
    public Task A_tooltip_closes_when_its_text_becomes_empty() => Headless.RunAsync(() =>
    {
        var button = new Button();
        ToolTip.SetTip(button, "5 ms");
        var window = new Window { Width = 300, Height = 200, Content = button };
        window.Show();
        window.Settle();
        ToolTip.SetIsOpen(button, true);
        Assert.True(ToolTip.GetIsOpen(button));

        ToolTip.SetTip(button, "");
        Assert.False(ToolTip.GetIsOpen(button));
        window.Close();
    });

    [Fact]
    public Task Dragging_the_interface_size_applies_it_when_let_go() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1600, Height = 900 };
        window.Show();
        window.Commands.Execute(AppCommands.Settings);
        window.Settle();
        var slider = window.Named<Slider>("ScaleSlider");
        var thumb = BoundsIn(slider.GetVisualDescendants().OfType<Thumb>().Single(), window).Center;

        window.MouseMove(thumb);
        window.MouseDown(thumb, MouseButton.Left);
        window.MouseMove(thumb + new Point(80, 0));
        window.Settle();
        var chosen = window.SettingsPage.ChosenUiScale;
        Assert.True(chosen > 1.0);
        Assert.Equal($"{Math.Round(chosen * 100):0} %", window.SettingsPage.UiScalePercent);
        Assert.Equal(1.0, window.SettingsPage.UiScale);

        window.MouseUp(thumb + new Point(80, 0), MouseButton.Left);
        Assert.Equal(chosen, window.SettingsPage.UiScale);
        window.Close();
    });

    [Fact]
    public Task The_interface_size_can_be_undone_in_a_narrow_pane() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1200, Height = 900 };
        window.Show();
        window.Close();

        window.SettingsPage.Open();
        var page = new SettingsView { DataContext = window.SettingsPage };
        var narrow = new Window { Width = 260, Height = 900, Content = page };
        narrow.Show();
        narrow.Settle();
        var slider = BoundsIn(narrow.Named<Slider>("ScaleSlider"), narrow);
        Assert.Equal(180, slider.Width, 1.0);
        Assert.True(slider.Right <= 260);
        narrow.Close();
    });

    [Fact]
    public Task Menus_are_drawn_at_the_interface_size() => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1200, Height = 760 };
        window.SettingsPage.UiScale = 1.5;
        window.Show();
        window.Settle();
        var file = window.Named<Menu>("MainMenu").Items.OfType<MenuItem>().First();

        file.Open();
        window.Settle();
        var item = file.Items.OfType<MenuItem>().First();
        var shown = item.TransformToVisual(TopLevel.GetTopLevel(item)!)!.Value;
        Assert.Equal(1.5, shown.M11, 3);
        window.Close();
    });

    [Fact]
    public Task The_title_bar_keeps_room_for_the_caption_buttons_at_every_size() => Headless.RunAsync(() =>
    {
        var window = new MainWindow(AppCommands.CreateRegistry(), TitleBarLayout.Windows) { Width = 1500, Height = 760 };
        window.Show();
        foreach (var scale in new[] { 0.9, 1.0, 1.5 })
        {
            window.SettingsPage.UiScale = scale;
            window.Settle();
            var bar = BoundsIn(window.Named<Border>("TitleBar"), window);
            Assert.Equal(bar.Height, window.ExtendClientAreaTitleBarHeightHint, 1.0);
            Assert.True(BoundsIn(window.Named<Button>("SearchBox"), window).Right <= bar.Right - 140);
        }

        window.Close();
    });
}
