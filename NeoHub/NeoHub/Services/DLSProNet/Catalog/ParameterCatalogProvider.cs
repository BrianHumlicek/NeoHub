using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace NeoHub.Services.DLSProNet.Catalog;

/// <summary>
/// Consults the registered <see cref="ICatalogSource"/>s in the order they were provided
/// and returns the first catalog found for a device, caching it. Register the preferred
/// source first (the DLS install, which carries real labels) and the fallback after
/// (the shipped bundle).
/// </summary>
public sealed class ParameterCatalogProvider : IParameterCatalogProvider
{
    private readonly IReadOnlyList<ICatalogSource> _sources;
    private readonly ILogger<ParameterCatalogProvider> _log;
    private readonly ConcurrentDictionary<string, Task<IParameterCatalog?>> _cache = new();

    public ParameterCatalogProvider(IEnumerable<ICatalogSource> sources, ILogger<ParameterCatalogProvider> log)
    {
        _sources = sources?.ToList() ?? throw new ArgumentNullException(nameof(sources));
        _log = log;
    }

    public Task<IParameterCatalog?> GetCatalogAsync(string deviceTypeId, string deviceVersion, CancellationToken ct = default)
    {
        var key = $"{deviceTypeId}_{deviceVersion}";
        return _cache.GetOrAdd(key, _ => LoadAsync(deviceTypeId, deviceVersion, ct));
    }

    private async Task<IParameterCatalog?> LoadAsync(string deviceTypeId, string deviceVersion, CancellationToken ct)
    {
        foreach (var source in _sources)
        {
            try
            {
                var catalog = await source.TryLoadAsync(deviceTypeId, deviceVersion, ct);
                if (catalog is not null)
                {
                    _log.LogInformation("Loaded catalog {Device} from {Source} ({Count} options).",
                        $"{deviceTypeId}_{deviceVersion}", source.Name, catalog.Options.Count);
                    return catalog;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Catalog source {Source} failed for {Device}; trying next.",
                    source.Name, $"{deviceTypeId}_{deviceVersion}");
            }
        }

        _log.LogWarning("No catalog source supplied a catalog for {Device}.", $"{deviceTypeId}_{deviceVersion}");
        return null;
    }
}
