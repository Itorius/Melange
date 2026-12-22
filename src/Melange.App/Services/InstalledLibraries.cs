using Melange.App.Views;
using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.App.Services;

/// <summary>Finds the libraries of installed simulators at start and adds them to the window.</summary>
internal static class InstalledLibraries
{
    /// <summary>
    /// Looks for LTspice (off the UI thread) and, when its library folder is found or set in
    /// <see cref="UserSettings.LTspiceLibraryFolder"/>, adds its symbols and standard models. Scan results are
    /// cached in the per-user state folder.
    /// </summary>
    public static async Task AddAsync(MainWindow window, HostEnvironment host, UserSettings settings)
    {
        var folder = settings.LTspiceLibraryFolder;
        var state = AppFolders.State();
        var source = await Task.Run(() =>
        {
            var installation = LTspiceLocator.Find(host, settings.LTspiceExecutable).FirstOrDefault();
            return LTspiceLibrarySource.For(installation, folder, state);
        }).ConfigureAwait(true);

        if (source is not null)
        {
            await window.AddLibraryAsync(source, type => [.. source.ModelsOf(type).Select(m => m.Name)]).ConfigureAwait(true);
        }
        else
        {
            // Without LTspice, projects that use its basic parts still connect and netlist; they draw as placeholders.
            await window.AddLibraryAsync(new LTspicePrimitives()).ConfigureAwait(true);
        }
    }
}
