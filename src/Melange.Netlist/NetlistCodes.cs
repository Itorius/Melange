namespace Melange.Netlist;

/// <summary>Diagnostic codes reported while building a netlist.</summary>
public static class NetlistCodes
{
    public const string NoGround = "erc.no-ground";
    public const string UnconnectedPin = "erc.unconnected-pin";
    public const string DuplicateDesignator = "erc.duplicate-designator";
    public const string UnknownComponent = "netlist.unknown-component";
    public const string Coupling = "netlist.coupling";
    public const string Tolerance = "netlist.tolerance";
    public const string EmptyCircuit = "netlist.empty";
    public const string RenamedNode = "netlist.renamed-node";
    public const string RenamedElement = "netlist.renamed-element";
    public const string UnresolvedPin = "netlist.unresolved-pin";
    public const string PortsShorted = "netlist.ports-shorted";
    public const string DuplicateParameter = "netlist.duplicate-parameter";
    public const string DirectiveUsesRenamedName = "netlist.directive-renamed-name";
}
