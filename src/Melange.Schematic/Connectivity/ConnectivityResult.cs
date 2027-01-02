using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Diagnostics;

namespace Melange.Schematic.Connectivity;

/// <summary>The nets of a document and how pins and objects map onto them.</summary>
public sealed class ConnectivityResult
{
    private readonly Dictionary<PinRef, Net> _pinToNet;
    private readonly Dictionary<ObjectId, ImmutableArray<Net>> _objectToNets;

    private readonly IReadOnlyDictionary<ObjectId, Bus> _buses;

    internal ConnectivityResult(ImmutableArray<Net> nets, ImmutableArray<Diagnostic> diagnostics, IReadOnlyDictionary<ObjectId, Bus> buses)
    {
        _buses = buses;
        Nets = nets;
        Diagnostics = diagnostics;
        _pinToNet = nets.SelectMany(n => n.Pins.Select(p => KeyValuePair.Create(p, n))).ToDictionary();

        var objects = new Dictionary<ObjectId, List<Net>>();
        foreach (var net in nets)
        {
            foreach (var id in net.Objects.Concat(net.Pins.Select(p => p.Component)).Distinct())
            {
                if (!objects.TryGetValue(id, out var list))
                {
                    objects[id] = list = [];
                }

                list.Add(net);
            }
        }

        _objectToNets = objects.ToDictionary(o => o.Key, o => o.Value.ToImmutableArray());
    }

    /// <summary>All nets, ground first, then by name.</summary>
    public ImmutableArray<Net> Nets { get; }

    /// <summary>Problems found while extracting nets, such as components whose definition is missing.</summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    public IReadOnlyDictionary<PinRef, Net> PinToNet => _pinToNet;

    public Net? NetOf(PinRef pin) => _pinToNet.GetValueOrDefault(pin);

    public Net? NetOf(ObjectId component, int pinIndex) => NetOf(new PinRef(component, pinIndex));

    public Net? FindNet(NetKey key) => Nets.FirstOrDefault(n => n.Key == key);

    /// <summary>The bus a wire, label, port or tap is; null when it is a single net.</summary>
    public Bus? BusOf(ObjectId id) => _buses.GetValueOrDefault(id);

    /// <summary>The single net of a wire, label, port or tap; null for a bus.</summary>
    public Net? NetAt(ObjectId id) => _buses.ContainsKey(id) ? null : NetsOf(id) is [var net, ..] ? net : null;

    /// <summary>The net that something is on which identifies a net, maybe one of another snapshot.</summary>
    public Net? NetOf(NetKey key)
    {
        if (key.PinIndex >= 0)
        {
            return NetOf(key.Object, key.PinIndex);
        }

        return key.Number < 0 ? NetAt(key.Object)
            : BusOf(key.Object) is { } bus && bus.Name.PlaceOf(key.Number) is { } place ? bus.Nets[place]
            : null;
    }

    /// <summary>The nets an object belongs to: one for a wire or label, one per pin for a component, and every net of a bus.</summary>
    public ImmutableArray<Net> NetsOf(ObjectId id) => _objectToNets.GetValueOrDefault(id, []);

    public Net? FindNet(string name) => Nets.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
}
