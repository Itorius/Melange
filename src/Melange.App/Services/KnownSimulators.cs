using Melange.Application.Settings;
using Melange.Netlist;
using Melange.Simulation;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.App.Services;

/// <summary>The simulators a project can run on.</summary>
internal static class KnownSimulators
{
    /// <summary>The models of the installed LTspice, for ngspice to use as well; null until they are found (<see cref="InstalledLibraries"/>).</summary>
    public static IModelLibrary? LTspiceModels { get; set; }

    /// <summary>All of them; the first runs projects that do not say what to use.</summary>
    public static IReadOnlyList<ISimulatorBackend> All { get; } = [new LTspiceBackend(), new NgspiceBackend(HostEnvironment.Current, null, LibraryModels)];

    /// <summary>Gives <see cref="LTspiceModels"/>, whenever a simulator asks.</summary>
    public static IModelLibrary? LibraryModels() => LTspiceModels;

    /// <summary>The simulator with an id, to ask about netlists; the first for none, or for one this version does not have.</summary>
    public static ISimulatorBackend Of(string? id) => All.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// <summary>What to call the simulator with an id; the id itself for one this version does not have.</summary>
    public static string NameOf(string id) => All.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? id;

    /// <summary>The simulator with an id, to run where the settings say or where it is installed.</summary>
    public static ISimulatorBackend Create(string? id, UserSettings? settings) => Of(id).Id == NgspiceBackend.SimulatorId
        ? new NgspiceBackend(HostEnvironment.Current, settings?.NgspiceExecutable, LibraryModels)
        : new LTspiceBackend(HostEnvironment.Current, settings?.LTspiceExecutable);
}
