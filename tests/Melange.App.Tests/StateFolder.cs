using System.Runtime.CompilerServices;

namespace Melange.App.Tests;

/// <summary>The window keeps what it builds, and what the user agreed to, in a folder of the user. Here it is another one.</summary>
internal static class StateFolder
{
    private static readonly string Folder = Directory.CreateTempSubdirectory("melange-state-").FullName;

    [ModuleInitializer]
    public static void Use()
    {
        Environment.SetEnvironmentVariable("MELANGE_STATE", Folder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The system empties its folder.
            }
        };
    }
}
