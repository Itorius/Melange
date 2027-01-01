using System.Text;
using System.Xml.Linq;
using Avalonia.Styling;
using Melange.App.Commands;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Application.Settings;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.Schematic;
using Melange.Schematic.Editing;
using SkiaSharp;

namespace Melange.App.Tests;

/// <summary>The export commands, from the command to the file. The files stay in TestResults/exports to look at.</summary>
public sealed class ExportTests
{
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Fixtures.Root(), "TestResults", "exports")).FullName;

    private sealed class FakeDialogs : IFileDialogs
    {
        public string? Export { get; set; }

        public string? Suggested { get; private set; }

        public IReadOnlyList<ExportFileType> Types { get; private set; } = [];

        public Task<string?> PickResultFileAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickExportFileAsync(string title, string suggestedName, IReadOnlyList<ExportFileType> types)
        {
            (Suggested, Types) = (suggestedName, types);
            return Task.FromResult(Export);
        }
    }

    /// <summary>A dark window, because exports are light in every theme.</summary>
    private MainWindow Window(FakeDialogs dialogs)
    {
        var window = new MainWindow { Width = 1200, Height = 760, RequestedThemeVariant = ThemeVariant.Dark };
        window.DataContext = new MainWindowViewModel(new SimulatorRegistry([new Melange.Simulators.LTspice.LTspiceBackend(Melange.Simulation.HostEnvironment.Current), new Melange.Simulators.Ngspice.NgspiceBackend()]), dialogs,
            new SettingsService(new SettingsStore(Path.Combine(_folder, "settings", "settings.json"))));
        window.Show();
        window.Settle();
        return window;
    }

    private string Out(string name)
    {
        var file = Path.Combine(_folder, name);
        File.Delete(file);
        return file;
    }

    private static MainWindowViewModel ViewModel(MainWindow window) => (MainWindowViewModel)window.DataContext!;

    private static string LastNotification(MainWindow window) => ViewModel(window).Notifications.History[0].Title;

    [Theory]
    [InlineData("butterworth-filter", 3)]
    [InlineData("audio-amplifier", 1)]
    [InlineData("current-sink", 1)]
    public Task A_schematic_becomes_a_PDF_with_a_page_per_sheet_or_an_image_of_the_shown_one(string sample, int pages) => Headless.RunAsync(async () =>
    {
        var dialogs = new FakeDialogs { Export = Out(sample + ".pdf") };
        var window = Window(dialogs);
        Assert.Null(await window.OpenProjectAsync(Path.Combine(Fixtures.Root(), "samples", sample, sample + ".mproj")));

        Assert.True(await window.ExportSchematicAsync());
        Assert.Equal(sample, dialogs.Suggested);
        Assert.Equal([".pdf", ".svg", ".png"], dialogs.Types.Select(t => t.Extension));
        Assert.Equal($"Exported {sample}.pdf", LastNotification(window));
        var pdf = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(dialogs.Export!));
        Assert.StartsWith("%PDF-", pdf, StringComparison.Ordinal);
        Assert.Contains($"/Count {pages}", pdf, StringComparison.Ordinal);

        dialogs.Export = Out(sample + ".svg");
        Assert.True(await window.ExportSchematicAsync());
        var svg = XDocument.Load(dialogs.Export!).Root!;
        Assert.NotNull(svg.Attribute("viewBox"));
        Assert.Contains(svg.Descendants(), e => e.Name.LocalName == "text");

        if (sample == "audio-amplifier")
        {
            // Its three junctions; Skia writes them as ellipses.
            Assert.Equal(3, svg.Descendants().Count(e => e.Name.LocalName is "circle" or "ellipse" && (string?)e.Attribute("fill") == "#1F5FA8"));
        }

        dialogs.Export = Out(sample + ".png");
        Assert.True(await window.ExportSchematicAsync());
        using var image = SKBitmap.Decode(dialogs.Export!);
        Assert.Equal(SKColors.White, image.GetPixel(1, 1));
        window.Close();
    });

    [Fact]
    public Task Selection_grid_and_markers_are_not_in_a_picture_and_text_is_whole() => Headless.RunAsync(async () =>
    {
        var dialogs = new FakeDialogs { Export = Out("text.png") };
        var window = Window(dialogs);
        var editor = window.Editor;
        var part = new ComponentInstance(ObjectId.NewId(), ComponentRef.Parse("melange-basic:resistor"), "R1", new GridPoint(0, 0)) { Properties = PropertyBag.Create(("value", "1k")) };
        editor.Apply(new AddObjects(editor.Sheet!.Id, [part]));
        Assert.True(await window.ExportSchematicAsync());
        var plain = await File.ReadAllBytesAsync(dialogs.Export!);
        editor.Selection = new HashSet<ObjectId> { part.Id };
        window.Settle();
        Assert.True(await window.ExportSchematicAsync());
        Assert.Equal(plain, await File.ReadAllBytesAsync(dialogs.Export!));

        using var small = SKBitmap.Decode(plain);
        Assert.DoesNotContain(small.Pixels, p => p.Red > 150 && p.Green < 60 && p.Blue < 60);
        editor.Apply(new AddObjects(editor.Sheet!.Id, [new TextItem(ObjectId.NewId(), new GridPoint(0, 160), "A long line of text that sticks out far to the right of its anchor\nand a second line")]));
        Assert.True(await window.ExportSchematicAsync());
        using var large = SKBitmap.Decode(dialogs.Export!);
        Assert.True(large.Width > small.Width * 3);
        Assert.All(Enumerable.Range(0, large.Height), y => Assert.Equal(SKColors.White, large.GetPixel(large.Width - 4, y)));
        window.Close();
    });

    [Theory]
    [InlineData("tran.raw", new[] { "V(in)", "V(out)" }, true)]
    [InlineData("ac.raw", new[] { "V(out)" }, false)]
    [InlineData("stepped.raw", new[] { "V(out)" }, false)]
    public Task A_plot_becomes_a_picture_and_its_data_a_table(string fixture, string[] vectors, bool cursors) => Headless.RunAsync(async () =>
    {
        var name = Path.GetFileNameWithoutExtension(fixture);
        var dialogs = new FakeDialogs();
        var window = Window(dialogs);
        await ViewModel(window).OpenAsync(Fixtures.LTspice(fixture));
        var plot = window.Results.SelectedPlot!;
        foreach (var vector in plot.Vectors.ToList())
        {
            vector.IsPlotted = vectors.Contains(vector.Name, StringComparer.OrdinalIgnoreCase);
        }

        await plot.Loaded;
        plot.ShowCursors = cursors;
        window.Settle();

        foreach (var extension in new[] { ".png", ".svg", ".pdf" })
        {
            dialogs.Export = Out($"plot-{name}{extension}");
            Assert.True(await window.ExportPlotAsync());
            Assert.Equal(name, dialogs.Suggested);
        }

        using (var image = SKBitmap.Decode(Path.Combine(_folder, $"plot-{name}.png")))
        {
            Assert.Equal(SKColors.White, image.GetPixel(2, 2));
            var colour = plot.PictureLegend[0].Color;
            Assert.Contains(image.Pixels, p => (p.Red, p.Green, p.Blue) == (colour.R, colour.G, colour.B));
        }

        // Without an extension, the file gets the one that was offered.
        var csv = Out($"plot-{name}.csv");
        dialogs.Export = Path.ChangeExtension(csv, null);
        Assert.True(await window.ExportCsvAsync());
        var lines = await File.ReadAllLinesAsync(csv);
        Assert.Equal(1 + plot.Plot.PointCount, lines.Length);
        Assert.Contains("V(out)", lines[0], StringComparison.OrdinalIgnoreCase);
        Assert.All(lines, l => Assert.Equal(lines[0].Count(c => c == ','), l.Count(c => c == ',')));
        window.Close();
    });

    [Fact]
    public Task Hidden_traces_and_unselected_steps_are_left_out() => Headless.RunAsync(async () =>
    {
        var dialogs = new FakeDialogs { Export = Out("some-steps.csv") };
        var window = Window(dialogs);
        await ViewModel(window).OpenAsync(Fixtures.LTspice("stepped.raw"));
        var plot = window.Results.SelectedPlot!;
        plot.Find("V(out)")!.IsPlotted = true;
        plot.Find("V(in)")!.IsPlotted = true;
        plot.Find("V(in)")!.IsHidden = true;
        plot.Steps[0].IsSelected = false;
        await plot.Loaded;
        window.Settle();

        Assert.True(await window.ExportCsvAsync());
        var lines = await File.ReadAllLinesAsync(dialogs.Export!);
        Assert.Equal(1 + plot.Steps.Skip(1).Sum(s => s.Step.Count), lines.Length);
        Assert.DoesNotContain("V(in)", lines[0], StringComparison.OrdinalIgnoreCase);
        window.Close();
    });

    [Fact]
    public Task S_parameters_become_a_Touchstone_file_for_each_run() => Headless.RunAsync(async () =>
    {
        var dialogs = new FakeDialogs { Export = Out("pad.s2p") };
        var window = Window(dialogs);
        Assert.False(await window.ExportTouchstoneAsync());
        Assert.Equal("Nothing to export", LastNotification(window));

        await ViewModel(window).OpenAsync(Fixtures.Ngspice("s-parameters.raw"));
        window.Settle();
        Assert.Equal(["SP Analysis", "Noise figure"], window.Results.Current!.Plots.Select(p => p.Name));
        Assert.Equal(["S11", "S21"], window.Results.SelectedPlot!.Legend.Select(v => v.Name));

        File.Delete(Out("pad_1.s2p"));
        await File.WriteAllTextAsync(Out("pad_2.s2p"), "mine");
        IReadOnlyList<string> asked = [];
        window.ConfirmReplace = files =>
        {
            asked = files;
            return Task.FromResult(false);
        };
        Assert.False(await window.ExportTouchstoneAsync());
        Assert.Equal(["pad_2.s2p"], asked);
        Assert.Equal([".s2p"], dialogs.Types.Select(t => t.Extension));

        window.ConfirmReplace = _ => Task.FromResult(true);
        Assert.True(await window.ExportTouchstoneAsync());
        Assert.Contains("# HZ S RI R 50", await File.ReadAllTextAsync(Path.Combine(_folder, "pad_1.s2p")), StringComparison.Ordinal);
        Assert.Contains("! R=100", await File.ReadAllTextAsync(Path.Combine(_folder, "pad_2.s2p")), StringComparison.Ordinal);

        window.Results.SelectedPlot!.Steps[0].IsSelected = false;
        Assert.True(await window.ExportTouchstoneAsync());
        Assert.Contains("! R=100", await File.ReadAllTextAsync(dialogs.Export!), StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public Task An_operating_point_is_a_table_and_nothing_to_draw() => Headless.RunAsync(async () =>
    {
        var dialogs = new FakeDialogs { Export = Out("op.csv") };
        var window = Window(dialogs);
        await ViewModel(window).OpenAsync(Fixtures.LTspice("op.raw"));
        window.Settle();

        Assert.True(await window.ExportCsvAsync());
        Assert.StartsWith("name,value,unit\r\n", await File.ReadAllTextAsync(dialogs.Export!), StringComparison.Ordinal);
        Assert.False(await window.ExportPlotAsync());
        Assert.Equal("Nothing to export", LastNotification(window));
        window.Close();
    });

    [Fact]
    public Task An_LTspice_export_asks_before_it_replaces_other_files() => Headless.RunAsync(async () =>
    {
        var folder = Path.Combine(_folder, "ltspice");
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.CreateDirectory(folder);
        var dialogs = new FakeDialogs { Export = Path.Combine(folder, "filter.asc") };
        var window = Window(dialogs);
        Assert.Null(await window.OpenProjectAsync(Path.Combine(Fixtures.Root(), "samples", "butterworth-filter", "butterworth-filter.mproj")));
        var asked = new List<string>();
        var answer = false;
        window.ConfirmReplace = files =>
        {
            asked.AddRange(files);
            return Task.FromResult(answer);
        };

        Assert.True(await window.ExportLTspiceAsync());
        Assert.True(await window.ExportLTspiceAsync());
        Assert.Empty(asked);
        Assert.False(window.Editor.IsDirty);

        var symbol = Path.Combine(folder, "melange-resistor.asy");
        await File.WriteAllTextAsync(symbol, "mine");
        Assert.False(await window.ExportLTspiceAsync());
        Assert.Equal(["melange-resistor.asy"], asked);
        Assert.Equal("mine", await File.ReadAllTextAsync(symbol));

        answer = true;
        Assert.True(await window.ExportLTspiceAsync());
        Assert.StartsWith("Version 4", await File.ReadAllTextAsync(symbol), StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public Task Cancelling_and_failing_say_so() => Headless.RunAsync(async () =>
    {
        var dialogs = new FakeDialogs();
        var window = Window(dialogs);
        Assert.False(await window.ExportSchematicAsync());
        Assert.Equal("Nothing to export", LastNotification(window));

        window.Editor.Apply(new AddObjects(window.Editor.Sheet!.Id, [new TextItem(ObjectId.NewId(), new GridPoint(0, 0), "text")]));
        Assert.False(await window.ExportSchematicAsync());
        Assert.Null(ViewModel(window).ErrorMessage);

        // The LTspice export started below makes its folder, so an earlier run can have left this one.
        var missing = Path.Combine(_folder, "missing");
        if (Directory.Exists(missing))
        {
            Directory.Delete(missing, recursive: true);
        }

        dialogs.Export = Path.Combine(missing, "folder", "a.pdf");
        Assert.False(await window.ExportSchematicAsync());
        Assert.StartsWith("Could not export a.pdf", ViewModel(window).ErrorMessage, StringComparison.Ordinal);
        foreach (var id in new[] { AppCommands.ExportSchematic, AppCommands.ExportLTspice, AppCommands.ExportPlot, AppCommands.ExportCsv })
        {
            Assert.True(window.Commands.Execute(id));
        }

        window.Close();
    });
}
