namespace Melange.Netlist.Tests;

/// <summary>
/// Compares output with a committed file under <c>golden/&lt;case&gt;/&lt;name&gt;</c>. Set
/// <c>MELANGE_UPDATE_GOLDENS=1</c> to write the current output instead, then review the diff.
/// </summary>
internal static class Golden
{
    public const string UpdateVariable = "MELANGE_UPDATE_GOLDENS";

    public static void Verify(string caseName, string fileName, string actual)
    {
        // Found from the repository root at run time: CI builds map source paths, so [CallerFilePath] cannot be used.
        var path = Path.Combine(RepositoryRoot(), "tests", "Melange.Netlist.Tests", "golden", caseName, fileName);
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Golden file {path} is missing. Run the tests with {UpdateVariable}=1 to create it.");
        var expected = File.ReadAllText(path).ReplaceLineEndings("\n");
        Assert.True(expected == actual,
            $"Output differs from {path}. If the change is intended, run with {UpdateVariable}=1 and review the diff.\n--- expected\n{expected}\n--- actual\n{actual}");
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Melange.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"Melange.slnx not found above {AppContext.BaseDirectory}.");
    }
}
