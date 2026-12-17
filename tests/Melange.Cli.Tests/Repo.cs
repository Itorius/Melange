namespace Melange.Cli.Tests;

internal static class Repo
{
    public static string Root { get; } = FindRoot();

    public static string Path(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    /// <summary>A copy of samples/rc-lowpass in a temporary folder, so runs do not write into the repository.</summary>
    public static string CopySample(string name)
    {
        var target = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "melange-cli-tests", Guid.NewGuid().ToString("N"));
        foreach (var file in Directory.EnumerateFiles(Path("samples", name), "*", SearchOption.AllDirectories))
        {
            var destination = System.IO.Path.Combine(target, System.IO.Path.GetRelativePath(Path("samples", name), file));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

        return target;
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "Melange.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
