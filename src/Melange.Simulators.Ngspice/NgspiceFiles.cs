namespace Melange.Simulators.Ngspice;

/// <summary>
/// The files of a run that just ended. On Windows something may still have them open for a moment after ngspice exited, and a
/// file that is open for writing can only be read by someone who allows that.
/// </summary>
internal static class NgspiceFiles
{
    private const int DeleteTries = 10;
    private static readonly TimeSpan DeletePause = TimeSpan.FromMilliseconds(50);

    /// <summary>The text of a file, or null when there is none.</summary>
    public static string? ReadText(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    /// <summary>Deletes a file, waiting a little for whoever still has it open. One that stays only takes some space.</summary>
    public static void Delete(string path)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (tries == DeleteTries)
                {
                    return;
                }

                Thread.Sleep(DeletePause);
            }
        }
    }
}
