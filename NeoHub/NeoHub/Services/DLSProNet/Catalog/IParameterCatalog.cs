namespace NeoHub.Services.DLSProNet.Catalog;

/// <summary>
/// An in-memory, read-only view of one device's option catalog: lookup by option ID,
/// and enumeration by group. The service layer depends on this abstraction and never
/// on how the catalog was sourced.
/// </summary>
public interface IParameterCatalog
{
    /// <summary>Device type id this catalog describes (e.g. "0059" for PowerSeries Neo HS2xxx).</summary>
    string DeviceTypeId { get; }

    /// <summary>Device version this catalog describes.</summary>
    string DeviceVersion { get; }

    /// <summary>All options, in no particular order.</summary>
    IReadOnlyCollection<CatalogOption> Options { get; }

    /// <summary>Look up a single option by id.</summary>
    bool TryGetOption(string optionId, out CatalogOption option);

    /// <summary>Distinct group paths present in the catalog.</summary>
    IReadOnlyCollection<string> GroupPaths { get; }

    /// <summary>Options whose <see cref="CatalogOption.GroupPath"/> equals <paramref name="groupPath"/>.</summary>
    IReadOnlyCollection<CatalogOption> OptionsInGroup(string groupPath);
}

/// <summary>
/// Default immutable catalog built from a set of <see cref="CatalogOption"/> records.
/// Indexes by option id and by group path at construction.
/// </summary>
public sealed class ParameterCatalog : IParameterCatalog
{
    private readonly Dictionary<string, CatalogOption> _byId;
    private readonly Dictionary<string, List<CatalogOption>> _byGroup;
    private readonly List<CatalogOption> _all;

    public ParameterCatalog(string deviceTypeId, string deviceVersion, IEnumerable<CatalogOption> options)
    {
        DeviceTypeId = deviceTypeId ?? throw new ArgumentNullException(nameof(deviceTypeId));
        DeviceVersion = deviceVersion ?? throw new ArgumentNullException(nameof(deviceVersion));

        _all = options?.ToList() ?? throw new ArgumentNullException(nameof(options));
        _byId = new Dictionary<string, CatalogOption>(_all.Count, StringComparer.OrdinalIgnoreCase);
        _byGroup = new Dictionary<string, List<CatalogOption>>(StringComparer.OrdinalIgnoreCase);

        foreach (var option in _all)
        {
            if (!_byId.TryAdd(option.OptionId, option))
                throw new ArgumentException($"Duplicate option id '{option.OptionId}' in catalog {deviceTypeId}_{deviceVersion}.");

            if (!_byGroup.TryGetValue(option.GroupPath, out var list))
                _byGroup[option.GroupPath] = list = new List<CatalogOption>();
            list.Add(option);
        }
    }

    public string DeviceTypeId { get; }
    public string DeviceVersion { get; }
    public IReadOnlyCollection<CatalogOption> Options => _all;
    public IReadOnlyCollection<string> GroupPaths => _byGroup.Keys;

    public bool TryGetOption(string optionId, out CatalogOption option)
    {
        if (optionId is not null && _byId.TryGetValue(optionId, out var found))
        {
            option = found;
            return true;
        }
        option = null!;
        return false;
    }

    public IReadOnlyCollection<CatalogOption> OptionsInGroup(string groupPath) =>
        _byGroup.TryGetValue(groupPath ?? "", out var list) ? list : Array.Empty<CatalogOption>();
}
