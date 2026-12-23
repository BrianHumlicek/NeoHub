using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet;

/// <summary>
/// One device archive (a <c>.com.vin</c>) as indexed from a DLS install: its identity and the
/// option-map files it references. Built from the archive header (<see cref="DlsDevice"/>) plus
/// the file's location, so a connected panel can be matched to the archive that describes it.
/// </summary>
public sealed record DlsArchiveEntry
{
    public required string FileName { get; init; }
    public required string FilePath { get; init; }
    public required ushort DeviceTypeId { get; init; }
    public required byte DeviceVersionId { get; init; }
    public required string DeviceVariant { get; init; }
    public required string DeviceType { get; init; }
    public required string DeviceVersion { get; init; }
    public required string DeviceProtocol { get; init; }

    /// <summary>The section-number option map (<c>.sec.bin</c>) this device uses, if any.</summary>
    public string? SectionNumberMapName { get; init; }

    /// <summary>The linear-address option map (<c>.map.bin</c>) this device uses, if any.</summary>
    public string? AddressMapName { get; init; }

    /// <summary>The sections file this device uses, if any.</summary>
    public string? SectionsFileName { get; init; }
}

/// <summary>
/// The archive chosen for a device. <see cref="ExactVersion"/> is false when the install has no archive
/// for the reported firmware version and the nearest one was used, so section numbers may differ.
/// </summary>
public sealed record DlsArchiveMatch(DlsArchiveEntry Entry, bool ExactVersion);

/// <summary>
/// Indexes the device archives in a DLS install and resolves a connected panel to the archive
/// that describes it, then loads that archive's option map. The index is built once from the
/// archive headers; resolution and map loading read the install on demand.
/// </summary>
public interface IDlsArchiveIndex
{
    /// <summary>Every archive found under the configured directory (empty when none is configured).</summary>
    IReadOnlyList<DlsArchiveEntry> Entries { get; }

    /// <summary>All archives for a given device type id, for the caller to choose among.</summary>
    IReadOnlyList<DlsArchiveEntry> FindCandidates(ushort deviceType);

    /// <summary>
    /// The archive that describes the device that sent <paramref name="header"/>, chosen from its type,
    /// software version and approval; null only when no archive has that device type.
    /// </summary>
    DlsArchiveMatch? ResolveBest(DeviceHeader header);

    /// <summary>
    /// Load and parse the section-number option map (<c>.sec.bin</c>) the entry references, or
    /// null when the entry names none or the file is not found under the install.
    /// </summary>
    Task<DlsOptionMap?> LoadSectionMapAsync(DlsArchiveEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Load and parse the entry's own device archive (<c>.com.vin</c>) option graph, which carries
    /// each option's data type. Join its options to a <see cref="DlsOptionMap"/> by
    /// <see cref="OptionId"/> to type the mapped sections. Null when the archive cannot be read.
    /// </summary>
    Task<DlsDeviceOptions?> LoadDeviceOptionsAsync(DlsArchiveEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Load and parse the entry's option tree from its ViewDevice archive (a <c>.vin</c>): the
    /// functional grouping DLS presents, to join to the mapped options by <see cref="OptionId"/>.
    /// Null when the entry has no view archive or it cannot be read.
    /// </summary>
    Task<DlsOptionTree?> LoadOptionTreeAsync(DlsArchiveEntry entry, CancellationToken ct = default);
}
