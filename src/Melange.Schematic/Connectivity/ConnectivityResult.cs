using System.Collections.Immutable;
using Melange.Core;
using Melange.Core.Diagnostics;

namespace Melange.Schematic.Connectivity;

/// <summary>The nets of a document and how pins and objects map onto them.</summary>
public sealed class ConnectivityResult
{
    private readonly Dictionary<PinRef, Net> _pinToNet;
    private readonly Dictionary<ObjectId, ImmutableArray<Net>> _objectToNets;

    internal ConnectivityResult(ImmutableArray<Net> nets, ImmutableArray<Diagnostic> diagnostics)
    {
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

    /// <summary>The nets an object belongs to: one for a wire or label, one per pin for a component.</summary>
    public ImmutableArray<Net> NetsOf(ObjectId id) => _objectToNets.GetValueOrDefault(id, []);

    public Net? FindNet(string name) => Nets.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
}
