namespace Melange.Results.Tests;

internal static class Fixtures
{
    public static string LTspice(string name) => Path.Combine(Root(), "tests", "fixtures", "ltspice", name);

    public static string Ngspice(string name) => Path.Combine(Root(), "tests", "fixtures", "ngspice", name);

    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Melange.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
