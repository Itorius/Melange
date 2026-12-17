namespace Melange.Netlist;

/// <summary>Diagnostic codes reported while building a netlist.</summary>
public static class NetlistCodes
{
    public const string NoGround = "erc.no-ground";
    public const string UnconnectedPin = "erc.unconnected-pin";
    public const string DuplicateDesignator = "erc.duplicate-designator";
    public const string UnknownComponent = "netlist.unknown-component";
    public const string EmptyCircuit = "netlist.empty";
    public const string RenamedNode = "netlist.renamed-node";
}
