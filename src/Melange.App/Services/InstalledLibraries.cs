using Melange.App.Views;
using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulators.LTspice;
using Melange.Simulators.LTspice.Library;

namespace Melange.App.Services;

/// <summary>
/// Finds the libraries of installed simulators and adds them to the window: at start, and later when LTspice was
/// installed in the meantime. One per window, used on the UI thread.
/// </summary>
internal sealed class InstalledLibraries(MainWindow window, HostEnvironment host, SettingsService settings, string? stateFolder = null)
{
    private readonly string _stateFolder = stateFolder ?? AppFolders.State();
    private bool _started;
    private bool _looking;

    /// <summary>Whether LTspice's own library was found and added.</summary>
    public bool HasLTspice { get; private set; }

    /// <summary>
    /// Looks for LTspice (off the UI thread) and, when its library folder is found or set in
    /// <see cref="UserSettings.LTspiceLibraryFolder"/>, adds its symbols and models. Scan results are
    /// cached in the per-user state folder. Does nothing once the library was added. LTspice unpacks its library when it
    /// is first started, so right after an installation there may be none yet; call this again later.
    /// </summary>
    public async Task AddAsync()
    {
        if (HasLTspice || _looking)
        {
            return;
        }

        _looking = true;
        try
        {
            var (folder, executable) = (settings.Current.LTspiceLibraryFolder, settings.Current.LTspiceExecutable);
            var source = await Task.Run(() => LTspiceLibrarySource.For(LTspiceLocator.Find(host, executable).FirstOrDefault(), folder, _stateFolder)).ConfigureAwait(true);
            if (source is not null)
            {
                HasLTspice = _started = true;
                KnownSimulators.LTspiceModels = new LTspiceModelLibrary(source.LibraryFolder);
                await window.AddLibraryAsync(source, type => [.. source.ModelsOf(type).Select(m => m.Name)]).ConfigureAwait(true);
            }
            else if (!_started)
            {
                // Without LTspice, projects that use its basic parts still connect and netlist; they draw as placeholders.
                _started = true;
                await window.AddLibraryAsync(new LTspicePrimitives()).ConfigureAwait(true);
            }
        }
        finally
        {
            _looking = false;
        }
    }
}
