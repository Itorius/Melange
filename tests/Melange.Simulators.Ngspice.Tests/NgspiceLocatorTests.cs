using Melange.Simulation;

namespace Melange.Simulators.Ngspice.Tests;

public class NgspiceLocatorTests
{
    private static HostEnvironment Fake(HostOs os, string[] files, string[]? path = null, string[]? folders = null) => new(
        os,
        f => files.Contains(f, StringComparer.Ordinal),
        f => (folders ?? []).Contains(f, StringComparer.Ordinal),
        LocalAppData: @"C:\Local",
        ProgramFiles: @"C:\Program Files",
        ProgramFilesX86: null,
        Home: null,
        Documents: null,
        ReadVersion: _ => null)
    {
        SearchPath = path ?? [],
    };

    private static string Windows(string root, string program = "ngspice_con.exe") => Path.Combine(root, "Spice64", "bin", program);

    [Fact]
    public void The_setting_comes_first_then_PATH_then_known_places_each_once()
    {
        var own = Path.Combine("/opt/ng", "ngspice");
        var inPath = Path.Combine("/home/u/bin", "ngspice");
        var known = Path.Combine("/usr/bin", "ngspice");

        var found = NgspiceLocator.Find(Fake(HostOs.Linux, [own, inPath, known], ["/home/u/bin", "/usr/bin", "/nowhere"]), own);

        Assert.Equal([own, inPath, known], found.Select(f => f.Executable));
        Assert.Equal([NgspiceLocator.ConfiguredSource, NgspiceLocator.PathSource, NgspiceLocator.PathSource], found.Select(f => f.Source));
        Assert.All(found, f => Assert.Equal(NgspiceBackend.SimulatorId, f.SimulatorId));
    }

    [Fact]
    public void Windows_runs_the_console_program()
    {
        var console = Windows(@"C:\");
        var window = Windows(@"C:\", "ngspice.exe");
        var host = Fake(HostOs.Windows, [console, window]);

        Assert.Equal(console, Assert.Single(NgspiceLocator.Find(host)).Executable);
        Assert.Equal(console, Assert.Single(NgspiceLocator.Find(host, window)).Executable);
        Assert.Equal(window, Assert.Single(NgspiceLocator.Find(Fake(HostOs.Windows, [window]))).Executable);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bin")]
    [InlineData("Spice64/bin")]
    public void A_folder_means_the_program_inside_it(string inside)
    {
        var folder = Path.Combine("/tools", "ng");
        var program = Path.Combine([folder, .. inside.Split('/', StringSplitOptions.RemoveEmptyEntries), "ngspice"]);

        Assert.Equal(program, Assert.Single(NgspiceLocator.Find(Fake(HostOs.Linux, [program], folders: [folder]), folder)).Executable);
    }

    [Fact]
    public void Homebrew_is_a_known_place_on_a_Mac() =>
        Assert.Equal(NgspiceLocator.KnownLocationSource, Assert.Single(NgspiceLocator.Find(Fake(HostOs.MacOS, [Path.Combine("/opt/homebrew/bin", "ngspice")]))).Source);

    [Fact]
    public void Nothing_is_found_where_there_is_nothing() => Assert.Empty(NgspiceLocator.Find(Fake(HostOs.Linux, []), "/nowhere/ngspice"));
}
