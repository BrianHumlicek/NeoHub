namespace NeoHub.Services.DLSProNet.Catalog;

/// <summary>
/// A place a parameter catalog can be loaded from. Implementations are tried in order
/// by <see cref="IParameterCatalogProvider"/>; a source returns null when it has no
/// catalog for the requested device, letting the provider fall through to the next one.
///
/// Two sources are planned:
///  - <c>DlsInstallCatalogSource</c> reads the user's own DLS install (the .com.vin
///    archives + SQLite DAL) at runtime. It may carry DSC's real labels, because it is
///    the user's own data, not something NeoHub redistributes.
///  - <c>BundledCatalogSource</c> reads a NeoHub-shipped catalog of re-expressed
///    functional facts (plus any independently authored labels). This is shippable.
/// </summary>
public interface ICatalogSource
{
    /// <summary>Short name for diagnostics/logging (e.g. "dls-install", "bundled").</summary>
    string Name { get; }

    /// <summary>
    /// Load the catalog for the given device, or null if this source does not have one.
    /// </summary>
    Task<IParameterCatalog?> TryLoadAsync(string deviceTypeId, string deviceVersion, CancellationToken ct = default);
}

/// <summary>
/// Resolves a device's catalog by consulting the registered <see cref="ICatalogSource"/>s
/// in priority order and caching the first hit per device.
/// </summary>
public interface IParameterCatalogProvider
{
    /// <summary>
    /// Returns the catalog for the device, or null if no source can supply one.
    /// Results are cached per (deviceTypeId, deviceVersion).
    /// </summary>
    Task<IParameterCatalog?> GetCatalogAsync(string deviceTypeId, string deviceVersion, CancellationToken ct = default);
}
