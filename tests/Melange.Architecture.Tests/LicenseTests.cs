using System.Text.Json;

namespace Melange.Architecture.Tests;

/// <summary>A published copy has the licence of everything in it (licenses/README.md).</summary>
public class LicenseTests
{
    /// <summary>The start of the names of packages without a licence file of their own, and the text kept for them.</summary>
    private static readonly Dictionary<string, string> Kept = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Avalonia"] = "Avalonia.txt",
        ["Avalonia.Fonts.Inter"] = "Inter.txt",
        ["Dock."] = "Dock.txt",
        ["MicroCom."] = "MicroCom.txt",
        ["ModelContextProtocol."] = "ModelContextProtocol.txt",
        ["SharpCompress"] = "SharpCompress.txt",
        ["Tmds.DBus."] = "Tmds.DBus.txt",
        ["Velopack"] = "Velopack.txt",
    };

    /// <summary>Parts of .NET, whose licence is copied from its runtime.</summary>
    private static readonly string[] PartsOfDotNet = ["Microsoft.Extensions.", "System."];

    [Fact]
    public void Every_package_of_the_app_has_its_licence()
    {
        var root = RepositoryRoot.Find();
        using var assets = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src", "Melange.App", "obj", "project.assets.json")));
        var packages = assets.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(l => l.Value.GetProperty("type").GetString() == "package")
            .ToList();
        Assert.NotEmpty(packages);

        var without = packages
            .Where(p => !HasLicenceFile(p.Value) && !Kept.Keys.Concat(PartsOfDotNet).Any(start => p.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Name);
        Assert.True(!without.Any(), "Add the licence of these packages to licenses/ and to this test: " + string.Join(", ", without));
        Assert.All(Kept.Values, text => Assert.True(File.Exists(Path.Combine(root, "licenses", text)), text));
    }

    // What the AddLicenses target of the app copies.
    private static bool HasLicenceFile(JsonElement package) => package.GetProperty("files").EnumerateArray()
        .Select(f => f.GetString()!)
        .Any(f => !f.Contains('/', StringComparison.Ordinal) && f.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase));
}
