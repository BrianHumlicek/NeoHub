namespace NeoHub.Services.DLSProNet.Catalog;

/// <summary>
/// How the raw option bytes should be interpreted. This is a functional fact
/// (re-expressed, not copied from DSC's catalog) describing the on-wire encoding
/// of an option's value. The actual encode/decode lives in a later codec layer;
/// this enum only classifies what that codec must do.
/// </summary>
public enum CatalogDataType
{
    /// <summary>Opaque bytes; no interpretation. Always valid as a fallback.</summary>
    Raw = 0,

    /// <summary>A single bit or 0/1 byte interpreted as a boolean.</summary>
    Bool,

    /// <summary>Unsigned integer, 1..4 bytes, big-endian (per <see cref="CatalogOption.Length"/>).</summary>
    UInt,

    /// <summary>Binary-coded decimal digits (DLS stores several numerics this way).</summary>
    Bcd,

    /// <summary>ASCII/label text, space-padded to <see cref="CatalogOption.Length"/>.</summary>
    Ascii,

    /// <summary>Integer whose values map to names via <see cref="CatalogOption.EnumValues"/>.</summary>
    Enumerated,

    /// <summary>A dotted firmware/version string (e.g. the System FirmwareVersion option).</summary>
    Version,
}

/// <summary>
/// One option in a device's parameter catalog: where its bytes live on the panel,
/// how long they are, and how to interpret them. This is the protocol-neutral shape
/// the service layer consumes, regardless of where the catalog was loaded from
/// (the user's DLS install, or a NeoHub-shipped bundle).
///
/// Addressing mirrors the DLS client's OptionIDAddressMap / OptionIDSectionNumberMap:
/// an option lives at <see cref="Address"/> within <see cref="Section"/>. The catalog
/// owns this mapping; the panel only enumerates which option IDs it supports and their
/// byte lengths (it never reveals meaning or address).
///
/// Only functional facts belong here. Human-readable <see cref="Label"/> text that
/// originates from DSC's catalog/translations is proprietary and must not be shipped;
/// it is populated only when loaded from the user's own DLS install, or independently
/// authored. See the catalog source implementations.
/// </summary>
public sealed record CatalogOption
{
    /// <summary>Stable option identifier (e.g. "System.FirmwareVersion", "Zone.103.Definition").</summary>
    public required string OptionId { get; init; }

    /// <summary>Section/page number the option lives in.</summary>
    public int Section { get; init; }

    /// <summary>Address of the option's first byte within its section.</summary>
    public int Address { get; init; }

    /// <summary>Length of the option's value in bytes.</summary>
    public int Length { get; init; }

    /// <summary>How to interpret the raw bytes.</summary>
    public CatalogDataType DataType { get; init; } = CatalogDataType.Raw;

    /// <summary>Dot-delimited group path for UI/navigation (e.g. "System/Communications").</summary>
    public string GroupPath { get; init; } = "";

    /// <summary>
    /// Human-readable label. Null when unknown (e.g. a functional-only bundle).
    /// Never a verbatim copy of DSC's catalog text in a shipped bundle.
    /// </summary>
    public string? Label { get; init; }

    /// <summary>For <see cref="CatalogDataType.Enumerated"/>: numeric value to display name.</summary>
    public IReadOnlyDictionary<long, string>? EnumValues { get; init; }

    /// <summary>Optional inclusive minimum for numeric options.</summary>
    public long? Min { get; init; }

    /// <summary>Optional inclusive maximum for numeric options.</summary>
    public long? Max { get; init; }

    /// <summary>True if the option is read-only (e.g. a reported version).</summary>
    public bool ReadOnly { get; init; }
}
