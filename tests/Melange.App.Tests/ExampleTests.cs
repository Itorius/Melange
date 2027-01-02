using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Views;
using Melange.Application;
using Melange.Core;
using Melange.Simulation;
using Melange.Simulation.CodeBlocks;
using Melange.Simulators.Ngspice;

namespace Melange.App.Tests;

public sealed class ExampleTests : IDisposable
{
    private static readonly string Shipped = Path.Combine(AppContext.BaseDirectory, "examples");
    private readonly string _folder = Directory.CreateTempSubdirectory("melange-app-examples-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Copies => Path.Combine(_folder, "Melange Examples");

    private (MainWindow Window, MainWindowViewModel ViewModel) Open(ExampleProjects examples)
    {
        var window = new MainWindow { Width = 1280, Height = 1000 };
        var viewModel = new MainWindowViewModel(new SimulatorRegistry([]), new StorageFileDialogs(window), examples: examples);
        window.DataContext = viewModel;
        window.Show();
        window.Settle();
        return (window, viewModel);
    }

    [Fact]
    public void Every_sample_in_the_repository_is_built_into_the_app_and_listed()
    {
        var samples = Path.Combine(Fixtures.Root(), "samples");
        var folders = Directory.GetDirectories(samples).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal);
        Assert.Equal(folders, ExampleProjects.All.Select(e => Path.GetDirectoryName(e.File)!).Order(StringComparer.Ordinal));

        Assert.Equal(ExampleProjects.All, new ExampleProjects(Shipped, Copies).Available);
        Assert.Empty(new ExampleProjects(Path.Combine(_folder, "nothing"), Copies).Available);
        Assert.Empty(Directory.GetFiles(Shipped, ".gitignore", SearchOption.AllDirectories));
    }

    [Fact]
    public Task An_example_opens_as_a_copy_that_keeps_the_users_changes() => Headless.RunAsync(async () =>
    {
        var examples = new ExampleProjects(Shipped, Copies);
        var (window, viewModel) = Open(examples);
        Assert.False(Directory.Exists(Copies));
        var original = Directory.GetFiles(Path.Combine(Shipped, "butterworth-filter"), "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);

        var example = ExampleProjects.All.Single(e => e.Title == "Butterworth filter");
        await viewModel.OpenExampleCommand.ExecuteAsync(example);
        var copy = Path.Combine(Copies, "butterworth-filter", "butterworth-filter.mproj");
        Assert.Null(viewModel.ErrorMessage);
        Assert.Equal(copy, window.Editor.Session.Path);
        Assert.False(window.Editor.IsDirty);
        Assert.False(window.Named<StartPage>("StartPage").IsVisible);
        Assert.Contains(Path.GetDirectoryName(copy)!, Assert.Single(viewModel.Notifications.Toasts).Message, StringComparison.Ordinal);

        window.Editor.Session.SetActiveProfile("Step response");
        Assert.True(await window.SaveProjectAsync());
        await window.NewProjectAsync();
        await viewModel.OpenExampleCommand.ExecuteAsync(example);
        Assert.Equal("Step response", window.Editor.Session.ActiveProfile!.Name);
        Assert.Single(viewModel.Notifications.Toasts);
        Assert.All(original, f => Assert.Equal(f.Value, File.ReadAllText(f.Key)));
        window.Close();
    });

    [Fact]
    public void An_interrupted_copy_is_completed_without_replacing_what_is_there()
    {
        var examples = new ExampleProjects(Shipped, Copies);
        var example = ExampleProjects.All.Single(e => e.Title == "Ring oscillator");
        var sheet = Path.Combine(Copies, "ring-oscillator", "sheets", "top.msch");
        Directory.CreateDirectory(Path.GetDirectoryName(sheet)!);
        File.WriteAllText(sheet, "mine");

        var (file, copied) = examples.Prepare(example);
        Assert.True(copied);
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(Copies, "ring-oscillator", "sheets", "inverter.msch")));
        Assert.Equal("mine", File.ReadAllText(sheet));
        Assert.Equal((file, false), examples.Prepare(example));
    }

    [Fact]
    public Task Every_example_opens() => Headless.RunAsync(async () =>
    {
        var (window, viewModel) = Open(new ExampleProjects(Shipped, Copies));
        window.ConfirmUnsaved = _ => Task.FromResult(UnsavedChoice.Discard);
        foreach (var example in viewModel.Examples)
        {
            await viewModel.OpenExampleCommand.ExecuteAsync(example);
            Assert.Null(viewModel.ErrorMessage);
            Assert.Equal(Path.GetFileNameWithoutExtension(example.File), window.Editor.ProjectName);
        }

        // The LTspice one is imported from where it is.
        Assert.Null(window.Editor.Session.Path);
        Assert.False(Directory.Exists(Path.Combine(Copies, "ltspice-import")));
        window.Close();
    });

    /// <summary>With the installed ngspice, found as in the app.</summary>
    [Fact]
    [Trait("Requires", "ngspice")]
    public Task Probing_the_bus_of_the_counter_plots_its_number() => Headless.RunAsync(async () =>
    {
        Assert.SkipWhen((await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken)).Count == 0, "ngspice is not installed.");
        var (window, viewModel) = Open(new ExampleProjects(Shipped, Copies));
        await viewModel.OpenExampleCommand.ExecuteAsync(ExampleProjects.All.Single(e => e.Title == "Decade counter"));
        window.Settle();
        Save("example-decade-counter-top");
        await window.Run.RunCommand.ExecuteAsync(null);
        var plot = window.Results.SelectedPlot!;
        await plot.Loaded;
        window.Settle();
        Assert.Equal(["number", "clearing"], plot.Lanes.Select(l => l.Name));
        Save("example-decade-counter");

        // The bus, and the same nets inside the block.
        await ProbeAsync(window.Editor.Sheet!.Labels.Single(l => l.Name == "count[3:0]").Id);
        Assert.Equal("hex(logic(V(count[3:0]), 2.5))", plot.Lanes[^1].Name);
        Assert.Equal("count[3:0]", plot.Lanes[^1].Label);
        Assert.Equal(["0", "1", "0", "2", "3", "2", "0", "4"], Enumerable.Range(0, 8).Select(plot.Lanes[^1].Wave.TextAt));
        Assert.True(window.Editor.OpenBlock(window.Editor.Sheet!.Components.Single(c => c.Designator == "X1").Id));
        window.Settle();
        await ProbeAsync(window.Editor.Sheet!.Ports.Single(p => p.Name == "Q[3:0]").Id);
        Assert.Equal(3, plot.Lanes.Count);
        Save("example-decade-counter-block");
        window.Close();

        async Task ProbeAsync(Melange.Core.ObjectId id)
        {
            window.Editor.Probe(id);
            await plot.Loaded;
            window.Settle();
            Assert.Null(window.Editor.Error);
        }

        void Save(string name)
        {
            using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
            Screenshots.Save(frame, name);
        }
    });

    /// <summary>The code of an example came with Melange, so there is no question. ngspice before 47 cannot run it because of the ADC.</summary>
    [Fact]
    [Trait("Requires", "ngspice")]
    public Task The_code_block_example_runs_without_a_question() => Headless.RunAsync(async () =>
    {
        var installed = await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken);
        Assert.SkipWhen(installed.Count == 0, "ngspice is not installed.");
        Assert.SkipWhen(await new CppCompiler(HostEnvironment.Current).DetectAsync(TestContext.Current.CancellationToken) is not { Problem: null }, "There is no C++ compiler.");
        var (window, viewModel) = Open(new ExampleProjects(Shipped, Copies));
        await viewModel.OpenExampleCommand.ExecuteAsync(ExampleProjects.All.Single(e => e.Title == "Digital buck converter"));
        window.Settle();
        Assert.Empty(window.Editor.Checks!.Diagnostics);
        window.Editor.Selection = new HashSet<ObjectId> { window.Editor.Sheet!.Components.Single(c => c.Designator == "A2").Id };
        window.Settle();
        Save("example-digital-buck-top");

        window.Run.AgreeToCode = _ => throw new InvalidOperationException("Nobody should be asked.");
        await window.Run.RunCommand.ExecuteAsync(null);
        window.Settle();
        if (IsBefore47(installed[0]))
        {
            Assert.Null(window.Results.SelectedPlot);
            window.Close();
            return;
        }

        var plot = window.Results.SelectedPlot!;
        await plot.Loaded;
        window.Settle();
        Save("example-digital-buck");
        window.Close();

        void Save(string name)
        {
            using var frame = window.CaptureRenderedFrame()!;
            Screenshots.Save(frame, name);
        }
    });

    [Fact]
    [Trait("Requires", "ngspice")]
    public Task The_Verilog_example_shows_the_numbers_of_a_sine() => Headless.RunAsync(async () =>
    {
        Assert.SkipWhen((await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken)).Count == 0, "ngspice is not installed.");
        Assert.SkipWhen(await new CppCompiler(HostEnvironment.Current).DetectAsync(TestContext.Current.CancellationToken) is not { Problem: null }, "There is no C++ compiler.");
        Assert.SkipWhen(await new Verilator(HostEnvironment.Current).DetectAsync(TestContext.Current.CancellationToken) is not { Problem: null }, "There is no Verilator.");
        var (window, viewModel) = Open(new ExampleProjects(Shipped, Copies));
        await viewModel.OpenExampleCommand.ExecuteAsync(ExampleProjects.All.Single(e => e.Title == "ADC in Verilog"));
        window.Settle();
        Assert.Empty(window.Editor.Checks!.Diagnostics);
        Save("example-sar-adc-top");
        window.Run.AgreeToCode = _ => throw new InvalidOperationException("Nobody should be asked.");
        foreach (var profile in new[] { "Sine", "One conversion" })
        {
            window.Editor.Session.SetActiveProfile(profile);
            await window.Run.RunCommand.ExecuteAsync(null);
            window.Settle();
            var plot = window.Results.SelectedPlot!;
            await plot.Loaded;
            window.Settle();
            Assert.Contains("number", plot.Lanes.Select(l => l.Name));
            Save("example-sar-adc-" + (profile == "Sine" ? "sine" : "one"));
        }

        window.Editor.OpenBlock(window.Editor.Sheet!.Components.Single(c => c.Designator == "X1").Id);
        window.Settle();
        Save("example-sar-adc-ladder");
        window.Close();

        void Save(string name)
        {
            using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
            Screenshots.Save(frame, name);
        }
    });

    /// <summary>ngspice before 47 cannot run it, and then the window says so.</summary>
    [Fact]
    [Trait("Requires", "ngspice")]
    public Task The_converters_show_a_staircase_and_its_number() => Headless.RunAsync(async () =>
    {
        var installed = await new NgspiceBackend().DetectAsync(TestContext.Current.CancellationToken);
        Assert.SkipWhen(installed.Count == 0, "ngspice is not installed.");
        var (window, viewModel) = Open(new ExampleProjects(Shipped, Copies));
        await viewModel.OpenExampleCommand.ExecuteAsync(ExampleProjects.All.Single(e => e.Title == "ADC and DAC"));
        window.Settle();
        Assert.Empty(window.Editor.Checks!.Diagnostics);
        Save("example-adc-dac-top");

        await window.Run.RunCommand.ExecuteAsync(null);
        window.Settle();
        if (IsBefore47(installed[0]))
        {
            Assert.Null(window.Results.SelectedPlot);
            Save("example-adc-dac-refused");
            window.Close();
            return;
        }

        var plot = window.Results.SelectedPlot!;
        await plot.Loaded;
        window.Settle();
        Assert.Equal(["number", "bits"], plot.Lanes.Select(l => l.Name));
        Assert.Contains("15", Enumerable.Range(0, 20).Select(plot.Lanes[0].Wave.TextAt));
        Save("example-adc-dac");

        window.Close();

        void Save(string name)
        {
            using var frame = (WriteableBitmap)window.CaptureRenderedFrame()!;
            Screenshots.Save(frame, name);
        }
    });

    [Fact]
    public Task A_copy_that_cannot_be_made_is_reported() => Headless.RunAsync(async () =>
    {
        File.WriteAllText(Copies, "a file where the folder should go");
        var (window, viewModel) = Open(new ExampleProjects(Shipped, Copies));
        await viewModel.OpenExampleCommand.ExecuteAsync(viewModel.Examples[0]);
        Assert.StartsWith("Could not open the example RC low-pass", viewModel.ErrorMessage, StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public Task The_start_page_the_menu_and_the_palette_list_the_examples() => Headless.RunAsync(() =>
    {
        var (window, viewModel) = Open(new ExampleProjects(Shipped, Copies));
        Assert.Equal(ExampleProjects.All.Count, window.Named<ItemsControl>("StartExamples").ItemCount);
        using (var frame = (WriteableBitmap)window.CaptureRenderedFrame()!)
        {
            Screenshots.Save(frame, "start-examples");
        }

        window.PaletteViewModel.Open();
        window.PaletteViewModel.Query = "buck";
        Assert.Equal("Open example: Buck converter", window.PaletteViewModel.Selected!.Title);
        window.PaletteViewModel.Close();

        var menu = window.GetLogicalDescendants().OfType<MenuItem>().Single(m => m.Name == "ExamplesMenu");
        Assert.True(menu.IsEnabled);
        ((MenuItem)menu.Parent!).IsSubMenuOpen = true;
        window.Settle();
        menu.IsSubMenuOpen = true;
        window.Settle();
        Assert.Equal(ExampleProjects.All.Count, menu.ItemCount);
        var first = (MenuItem)menu.ContainerFromIndex(0)!;
        Assert.Same(viewModel.OpenExampleCommand, first.Command);
        Assert.Same(viewModel.Examples[0], first.CommandParameter);
        window.Close();
    });

    [Fact]
    public Task Opening_an_example_does_not_change_how_the_rows_look() => Headless.RunAsync(async () =>
    {
        var (window, viewModel) = Open(new ExampleProjects(Shipped, Copies));
        var rows = window.Named<ItemsControl>("StartExamples").GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(viewModel.Examples.Count, rows.Count);
        (string? Background, string? Foreground)[] Look() =>
            [.. rows.Select(r => r.GetVisualDescendants().OfType<ContentPresenter>().First()).Select(p => (p.Background?.ToString(), p.Foreground?.ToString()))];
        var before = Look();

        // Opening that takes a while: the rows are disabled, so a double click does not open twice.
        var opened = new TaskCompletionSource<string?>();
        viewModel.ProjectOpener = _ => opened.Task;
        var opening = viewModel.OpenExampleCommand.ExecuteAsync(viewModel.Examples[0]);
        window.Settle();
        Assert.All(rows, r => Assert.False(r.IsEffectivelyEnabled));
        Assert.Equal(before, Look());

        opened.SetResult("");
        await opening;
        window.Close();
    });

    private static bool IsBefore47(SimulatorInstallation ngspice) => int.Parse(ngspice.Version!.Split('.', '+', '-')[0], System.Globalization.CultureInfo.InvariantCulture) < 47;
}
