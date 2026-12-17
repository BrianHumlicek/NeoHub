using Microsoft.Extensions.Logging;

namespace NeoHub.Services.DLSProNet.Catalog;

/// <summary>
/// Loads a catalog from the user's own DLS installation (the per-model
/// <c>{TypeID:X4}_{VerID:X2}{Variant}.com.vin</c> archives under the DLS Archives
/// folder, joined with the Translations strings, and the SQLite DAL for per-account
/// values). Because it reads the user's own install, it may carry DSC's real labels.
///
/// NOT YET IMPLEMENTED. Decoding the .com.vin archive requires the custom
/// SerializationReader format (in Tyco.TSP.COMMON) and a join to the translation
/// resources; that is a bounded, separate RE task. Until then this source always
/// returns null so the provider falls through to <see cref="BundledCatalogSource"/>.
/// It is wired in now so the import seam exists and is registered first (preferred).
/// </summary>
public sealed class DlsInstallCatalogSource : ICatalogSource
{
    private readonly string? _archivesDirectory;
    private readonly ILogger<DlsInstallCatalogSource> _log;

    /// <param name="archivesDirectory">
    /// Path to the user's DLS Archives folder, or null if not configured.
    /// </param>
    public DlsInstallCatalogSource(string? archivesDirectory, ILogger<DlsInstallCatalogSource> log)
    {
        _archivesDirectory = archivesDirectory;
        _log = log;
    }

    public string Name => "dls-install";

    public Task<IParameterCatalog?> TryLoadAsync(string deviceTypeId, string deviceVersion, CancellationToken ct = default)
    {
        // TODO(dlspronet): implement .com.vin SerializationReader decode + translations join.
        // Tracked separately; see the DLS protocol/catalog RE notes. Returning null keeps the
        // provider falling through to the shipped bundle until this lands.
        if (!string.IsNullOrEmpty(_archivesDirectory))
            _log.LogDebug("DLS-install catalog source not yet implemented; archives at {Dir} ignored for {Device}.",
                _archivesDirectory, $"{deviceTypeId}_{deviceVersion}");

        return Task.FromResult<IParameterCatalog?>(null);
    }
}
