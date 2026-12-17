using System.Globalization;

namespace NeoHub.Services.DLSProNet.Catalog;

/// <summary>
/// JSON-serializable shape of a shippable catalog. One file per device
/// (named <c>{deviceTypeId}_{deviceVersion}.json</c>). This is the format
/// NeoHub distributes and that the DLS-install importer can emit, so the
/// same loader reads both the shipped bundle and a converted install export.
///
/// Keep only functional facts here. In a shipped file, <see cref="CatalogOptionFile.Label"/>
/// is either omitted or independently authored, never a verbatim copy of DSC's text.
/// </summary>
public sealed record CatalogFile
{
    public int SchemaVersion { get; init; } = 1;
    public string DeviceTypeId { get; init; } = "";
    public string DeviceVersion { get; init; } = "";
    public List<CatalogOptionFile> Options { get; init; } = new();

    /// <summary>Build the in-memory catalog from this file's contents.</summary>
    public IParameterCatalog ToCatalog() =>
        new ParameterCatalog(DeviceTypeId, DeviceVersion, Options.Select(o => o.ToOption()));
}

/// <summary>JSON shape of a single option. Mirrors <see cref="CatalogOption"/> with string-keyed enums.</summary>
public sealed record CatalogOptionFile
{
    public string OptionId { get; init; } = "";
    public int Section { get; init; }
    public int Address { get; init; }
    public int Length { get; init; }
    public string DataType { get; init; } = nameof(CatalogDataType.Raw);
    public string Group { get; init; } = "";
    public string? Label { get; init; }

    /// <summary>Numeric value (as a string, for JSON) to display name, for enumerated options.</summary>
    public Dictionary<string, string>? Enum { get; init; }

    public long? Min { get; init; }
    public long? Max { get; init; }
    public bool ReadOnly { get; init; }

    public CatalogOption ToOption()
    {
        if (!System.Enum.TryParse<CatalogDataType>(DataType, ignoreCase: true, out var dataType))
            dataType = CatalogDataType.Raw;

        IReadOnlyDictionary<long, string>? enumValues = null;
        if (Enum is { Count: > 0 })
        {
            var map = new Dictionary<long, string>(Enum.Count);
            foreach (var kvp in Enum)
            {
                if (long.TryParse(kvp.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    map[value] = kvp.Value;
            }
            enumValues = map;
        }

        return new CatalogOption
        {
            OptionId = OptionId,
            Section = Section,
            Address = Address,
            Length = Length,
            DataType = dataType,
            GroupPath = Group,
            Label = Label,
            EnumValues = enumValues,
            Min = Min,
            Max = Max,
            ReadOnly = ReadOnly,
        };
    }
}
