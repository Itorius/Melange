using Avalonia.Media.Imaging;

namespace Melange.Controls.Tests;

/// <summary>
/// Saves rendered frames to TestResults/screenshots at the repository root, which CI uploads with
/// the test results, so a PR can show how a change looks in light and dark.
/// </summary>
internal static class Screenshots
{
    public static string Save(Bitmap frame, string name)
    {
        var dir = Path.Combine(RepositoryRoot(), "TestResults", "screenshots");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".png");
        frame.Save(path, new PngBitmapEncoderOptions());
        return path;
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

        return AppContext.BaseDirectory;
    }
}
