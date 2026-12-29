using System.ComponentModel;
using System.Diagnostics;

namespace Melange.App.Services;

/// <summary>Other running copies of this Melange. Installing an update closes them without asking, so it waits for them.</summary>
public static class RunningCopies
{
    /// <summary>Whether the program this process runs also runs in another process.</summary>
    public static bool Others()
    {
        using var self = Process.GetCurrentProcess();
        var found = false;
        foreach (var process in Process.GetProcessesByName(self.ProcessName))
        {
            using (process)
            {
                found |= process.Id != self.Id && IsSameProgram(process);
            }
        }

        return found;
    }

    private static bool IsSameProgram(Process process)
    {
        try
        {
            return process.MainModule?.FileName is not { } path || string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            // It has just ended.
            return false;
        }
        catch (Win32Exception)
        {
            // It may not be looked at: assume the worst, which only puts the update off.
            return true;
        }
    }
}
