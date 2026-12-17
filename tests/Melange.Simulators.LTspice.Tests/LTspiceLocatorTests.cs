using Melange.Simulation;

namespace Melange.Simulators.LTspice.Tests;

public class LTspiceLocatorTests
{
    private static HostEnvironment Fake(HostOs os, string[] files, string[]? folders = null) => new(
        os,
        path => files.Contains(path, StringComparer.OrdinalIgnoreCase),
        path => (folders ?? []).Contains(path, StringComparer.OrdinalIgnoreCase),
        LocalAppData: @"C:\Users\u\AppData\Local",
        ProgramFiles: @"C:\Program Files",
        ProgramFilesX86: @"C:\Program Files (x86)",
        Home: os == HostOs.MacOS ? "/Users/u" : @"C:\Users\u",
        Documents: @"C:\Users\u\Documents",
        ReadVersion: path => path.EndsWith("XVIIx64.exe", StringComparison.Ordinal) ? "17.1.0" : "26.2.1");

    private static string Win(params string[] parts) => Path.Combine(parts);

    [Fact]
    public void Finds_the_per_user_install_with_its_library()
    {
        var exe = Win(@"C:\Users\u\AppData\Local", "Programs", "ADI", "LTspice", "LTspice.exe");
        var lib = Win(@"C:\Users\u\AppData\Local", "LTspice", "lib");

        var found = Assert.Single(LTspiceLocator.Find(Fake(HostOs.Windows, [exe], [lib])));

        Assert.Equal(exe, found.Executable);
        Assert.Equal("26.2.1", found.Version);
        Assert.Equal(lib, found.LibraryFolder);
        Assert.Equal(LTspiceLocator.KnownLocationSource, found.Source);
    }

    [Fact]
    public void Finds_system_wide_and_XVII_installs_newest_first()
    {
        var current = Win(@"C:\Program Files", "ADI", "LTspice", "LTspice.exe");
        var xvii = Win(@"C:\Program Files", "LTC", "LTspiceXVII", "XVIIx64.exe");
        var xviiLib = Win(@"C:\Users\u\Documents", "LTspiceXVII", "lib");

        var found = LTspiceLocator.Find(Fake(HostOs.Windows, [xvii, current], [xviiLib]));

        Assert.Equal([current, xvii], found.Select(f => f.Executable));
        Assert.Equal("17.1.0", found[1].Version);
        Assert.Equal(xviiLib, found[1].LibraryFolder);
        Assert.Null(found[0].LibraryFolder);
    }

    [Fact]
    public void Configured_path_comes_first_and_is_not_listed_twice()
    {
        var exe = Win(@"C:\Users\u\AppData\Local", "Programs", "ADI", "LTspice", "LTspice.exe");
        var custom = @"D:\Tools\LTspice\LTspice.exe";

        var found = LTspiceLocator.Find(Fake(HostOs.Windows, [exe, custom]), custom);
        Assert.Equal([custom, exe], found.Select(f => f.Executable));
        Assert.Equal(LTspiceLocator.ConfiguredSource, found[0].Source);

        var same = LTspiceLocator.Find(Fake(HostOs.Windows, [exe]), exe);
        Assert.Equal(LTspiceLocator.ConfiguredSource, Assert.Single(same).Source);
    }

    [Fact]
    public void Configured_folder_means_the_program_in_it()
    {
        var folder = @"D:\Tools\LTspice";
        var exe = Path.Combine(folder, "LTspice.exe");

        var found = LTspiceLocator.Find(Fake(HostOs.Windows, [exe], [folder]), folder);

        Assert.Equal(exe, Assert.Single(found).Executable);
    }

    [Fact]
    public void Finds_the_macOS_app_bundle()
    {
        const string exe = "/Applications/LTspice.app/Contents/MacOS/LTspice";

        var found = Assert.Single(LTspiceLocator.Find(Fake(HostOs.MacOS, [exe])));

        Assert.Equal(exe, found.Executable);
    }

    [Fact]
    public void Configured_macOS_app_bundle_means_the_program_in_it()
    {
        const string bundle = "/Users/u/Tools/LTspice.app";
        var exe = Path.Combine(bundle, "Contents", "MacOS", "LTspice");

        var found = LTspiceLocator.Find(Fake(HostOs.MacOS, [exe], [bundle]), bundle);

        Assert.Equal(exe, Assert.Single(found).Executable);
    }

    [Fact]
    public void Nothing_installed_finds_nothing()
    {
        Assert.Empty(LTspiceLocator.Find(Fake(HostOs.Windows, [])));
        Assert.Empty(LTspiceLocator.Find(Fake(HostOs.Linux, [])));
        Assert.Empty(LTspiceLocator.Find(Fake(HostOs.Windows, []), @"D:\missing\LTspice.exe"));
    }
}
