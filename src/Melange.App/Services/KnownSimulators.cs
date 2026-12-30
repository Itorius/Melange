using Melange.Application.Settings;
using Melange.Simulation;
using Melange.Simulators.LTspice;
using Melange.Simulators.Ngspice;

namespace Melange.App.Services;

/// <summary>The simulators a project can run on.</summary>
internal static class KnownSimulators
{
    /// <summary>All of them; the first runs projects that do not say what to use.</summary>
    public static IReadOnlyList<ISimulatorBackend> All { get; } = [new LTspiceBackend(), new NgspiceBackend()];

    /// <summary>The simulator with an id, to ask about netlists; the first for none, or for one this version does not have.</summary>
    public static ISimulatorBackend Of(string? id) => All.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// <summary>The simulator with an id, to run where the settings say or where it is installed.</summary>
    public static ISimulatorBackend Create(string? id, UserSettings? settings) => Of(id).Id == NgspiceBackend.SimulatorId
        ? new NgspiceBackend(HostEnvironment.Current, settings?.NgspiceExecutable)
        : new LTspiceBackend(HostEnvironment.Current, settings?.LTspiceExecutable);
}
