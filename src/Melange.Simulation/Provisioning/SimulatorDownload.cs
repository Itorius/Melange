namespace Melange.Simulation.Provisioning;

/// <summary>
/// What a simulator's vendor publishes to install it (docs/architecture/05-simulators.md, "Provisioning"): a Windows Installer package,
/// or an archive to unpack, under an address of its own version, so its hash is known.
/// </summary>
/// <param name="SimulatorId">The backend id, such as <c>ltspice</c>.</param>
/// <param name="DisplayName">The simulator's name, such as "LTspice".</param>
/// <param name="Vendor">Who publishes it.</param>
/// <param name="Version">The version, as shown to the user.</param>
/// <param name="Url">The vendor's address of the installer.</param>
/// <param name="Domain">The vendor's domain; the download never leaves it, also when it is redirected.</param>
/// <param name="SizeInBytes">How large the file is.</param>
/// <param name="Sha256">The file's SHA-256 in hex.</param>
public sealed record SimulatorDownload(
    string SimulatorId,
    string DisplayName,
    string Vendor,
    string Version,
    Uri Url,
    string Domain,
    long SizeInBytes,
    string Sha256)
{
    /// <summary>
    /// For an archive, the one folder in it, which is put among the user's programs under the same name; null for an installer.
    /// </summary>
    public string? ArchiveFolder { get; init; }

    /// <summary>Whether the archive has its files without a folder around them, and <see cref="ArchiveFolder"/> is only where they go.</summary>
    public bool IsArchiveWithoutFolder { get; init; }

    /// <summary>Who made the files, when that is not the vendor; null when it is.</summary>
    public string? BuiltBy { get; init; }

    /// <summary>The name of its licence, when the archive does not have it; null when it does.</summary>
    public string? Licence { get; init; }

    /// <summary>Another host that the vendor's address leads to, where the site keeps its files; null when it has none.</summary>
    public string? FileDomain { get; init; }

    /// <summary>How much room an archive takes when it is unpacked, for one where that is much more; 0 when it is not worth telling.</summary>
    public long UnpackedBytes { get; init; }

    /// <summary>Whether <paramref name="address"/> is HTTPS on the vendor's domain, or the one of its files.</summary>
    public bool Allows(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.IsAbsoluteUri
            && address.Scheme == Uri.UriSchemeHttps
            && address.IsDefaultPort
            && (address.IdnHost.Equals(Domain, StringComparison.OrdinalIgnoreCase)
                || address.IdnHost.EndsWith("." + Domain, StringComparison.OrdinalIgnoreCase)
                || address.IdnHost.Equals(FileDomain, StringComparison.OrdinalIgnoreCase));
    }
}
