using System.Runtime.InteropServices;
using Melange.Library.VerilogA;
using Melange.Simulation.VerilogA;

namespace Melange.Simulation.Tests;

public sealed class VerilogATests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "melange-openvaf", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static byte[] Fixture(string name)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Melange.slnx")))
            {
                return File.ReadAllBytes(Path.Combine(folder.FullName, "tests", "fixtures", "osdi", name));
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }

    private static HostEnvironment Host(HostOs os, IReadOnlyList<string> files, params string[] path) =>
        new(os, files.Contains, f => files.Any(x => x.StartsWith(f + (os == HostOs.Windows ? '\\' : '/'), StringComparison.Ordinal) || Path.GetDirectoryName(x) == f), @"C:\local", @"C:\programs", null, "/home/me", null, _ => null) { SearchPath = path };

    [Theory]
    [InlineData("linux-x64.osdi", HostOs.Linux, "Linux on x64")]
    [InlineData("windows-x64.osdi", HostOs.Windows, "Windows on x64")]
    public void A_compiled_model_is_read_without_loading_it(string name, HostOs os, string platform)
    {
        var file = OsdiFile.Read(Fixture(name));

        Assert.Equal((os, platform, new Version(0, 4)), (file.Os, file.Platform, file.Version));
        Assert.Equal(file.IsForThisComputer, HostEnvironment.Current.Os == os && RuntimeInformation.ProcessArchitecture == Architecture.X64);
        var module = Assert.Single(file.Modules);
        Assert.Equal(("test_resistor", null), (module.Name, module.Problem));
        Assert.Equal(["p", "n"], module.Ports);
        Assert.Equal(
            [("r", VerilogAType.Real, "Resistance", "Ohm", true), ("tc1", VerilogAType.Real, "Linear temperature coefficient", "1/K", false), ("kind", VerilogAType.Integer, "Kind", "", false), ("maker", VerilogAType.Text, "Maker", "", false)],
            module.Parameters.Where(p => p.Name != "m").Select(p => (p.Name, p.Type, p.Description, p.Unit, p.IsInstance)).OrderBy(p => p.Item5 ? 0 : 1));
    }

    [Theory]
    [InlineData("linux-x64.osdi")]
    [InlineData("windows-x64.osdi")]
    public void A_damaged_file_is_refused_and_nothing_else_happens(string name)
    {
        var whole = Fixture(name);
        for (var length = 0; length < whole.Length; length += 97)
        {
            Read(whole.AsMemory(0, length));
        }

        var random = new Random(1);
        for (var i = 0; i < 300; i++)
        {
            var bytes = whole.ToArray();
            for (var k = 0; k < 20; k++)
            {
                bytes[random.Next(k % 2 == 0 ? 1024 : bytes.Length)] = (byte)random.Next(256);
            }

            Read(bytes);
        }

        // The symbols at the end may be missing.
        Assert.Throws<InvalidDataException>(() => OsdiFile.Read(whole.AsMemory(0, whole.Length / 2)));

        static void Read(ReadOnlyMemory<byte> bytes)
        {
            try
            {
                OsdiFile.Read(bytes);
            }
            catch (InvalidDataException)
            {
                // The one exception that callers know.
            }
        }
    }

    [Fact]
    public void Another_file_is_not_a_compiled_model() =>
        Assert.Equal("it is not a compiled model", Assert.Throws<InvalidDataException>(() => OsdiFile.Read(new byte[1000])).Message);

    [Fact]
    public void OpenVAF_is_found_at_the_users_choice_then_in_PATH_then_where_Melange_puts_it()
    {
        // Paths are joined with this system's separator, so a Windows computer can only be played on Windows.
        string At(params string[] parts) => Path.Combine(parts);
        string[] files = [At("/opt/vaf", "openvaf"), At("/usr/mine", "openvaf-r"), At("/usr/mine", "openvaf"), At("/home/me", ".local", "bin", "openvaf-r")];
        var host = Host(HostOs.Linux, files, "/usr/mine", "/usr/other");

        Assert.Equal([files[0], files[1], files[3]], OpenVafLocator.Find(host, files[0]).Select(f => f.Executable));
        Assert.Equal([files[1], files[3]], OpenVafLocator.Find(host, "/wrong").Select(f => f.Executable));
        var known = At(@"C:\local", "Programs", OpenVafLocator.InstallFolder, "openvaf-r.exe");
        Assert.Equal([known], OpenVafLocator.Find(Host(HostOs.Windows, [known])).Select(f => f.Executable));
        var gcc = At(@"C:\", "w64devkit", "bin", "gcc.exe");
        Assert.Equal(gcc, OpenVafLocator.FindGcc(Host(HostOs.Windows, [gcc])));
        var clion = At(@"C:\local", "Programs", "CLion", "bin", "mingw", "bin", "gcc.exe");
        Assert.Equal(clion, OpenVafLocator.FindGcc(Host(HostOs.Windows, [clion])));
        Assert.Null(OpenVafLocator.FindGcc(Host(HostOs.Linux, [gcc])));
    }

    [Fact]
    public void Mistakes_have_their_file_and_line()
    {
        var errors = OpenVafCompiler.ErrorsIn(
            [
                "warning: something small",
                "  --> /tmp/work/a.va:1:1",
                "error: 'rr' was not found in the current scope",
                "  --> /tmp/work/sub/b.va:12:34",
                "   |",
                "error[L012]: no place",
                "warning: another",
                "  --> /tmp/work/a.va:2:1",
                "error: could not compile `a.va` due to 2 previous errors",
            ], "/tmp/work");

        Assert.Equal([new("sub/b.va", 12, "'rr' was not found in the current scope"), new(null, 0, "no place")], errors);
        Assert.Equal(["sub/b.va:12: 'rr' was not found in the current scope", "no place"], errors.Select(e => e.ToString()));
    }

    [Fact]
    public async Task A_missing_linker_is_told_although_OpenVAF_ends_with_code_0()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The stand-in for OpenVAF is a shell script.");
            return;
        }

        var program = Path.Combine(Directory.CreateDirectory(_folder).FullName, "openvaf-r");
        await File.WriteAllTextAsync(program, "#!/bin/sh\necho 'error: linker not found: program not found' >&2\necho 'error: failed to compile m.va' >&2\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var model = VerilogAModel.FromSource("m", [new("m.va", "")]);

        async Task<string> ProblemOn(HostOs os) => Assert.Single((await new OpenVafCompiler(Host(os, [program]), Path.Combine(_folder, "built"), () => program).CompileAsync(model, cancellationToken: TestContext.Current.CancellationToken)).Errors).ToString();

        Assert.Contains("needs the program ld", await ProblemOn(HostOs.Linux), StringComparison.Ordinal);
        Assert.Contains("Install the C++ compiler in Settings", await ProblemOn(HostOs.Windows), StringComparison.Ordinal);
        Assert.Equal("OpenVAF could not link the model: error: linker not found: program not found", await ProblemOn(HostOs.MacOS));
    }

    [Fact]
    public async Task Without_OpenVAF_the_problem_says_where_to_get_it()
    {
        var compiler = new OpenVafCompiler(Host(HostOs.Linux, []), _folder);

        var build = await compiler.CompileAsync(VerilogAModel.FromSource("m", [new("m.va", "")]), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(build.Path);
        Assert.Equal("OpenVAF, which compiles Verilog-A models, is not installed. Get it in Settings under Simulators.", Assert.Single(build.Errors).ToString());
        Assert.False(Directory.Exists(_folder));
    }
}
