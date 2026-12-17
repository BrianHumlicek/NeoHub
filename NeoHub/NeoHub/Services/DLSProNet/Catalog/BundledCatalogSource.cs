using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace NeoHub.Services.DLSProNet.Catalog;

/// <summary>
/// Loads a catalog from a NeoHub-shipped directory of JSON files, one per device,
/// named <c>{deviceTypeId}_{deviceVersion}.json</c> with a fallback to
/// <c>{deviceTypeId}.json</c> (a version-independent catalog). The directory is the
/// unit of distribution; zipping it for release is trivial and does not change this loader.
///
/// Only functional facts ship here. See <see cref="CatalogFile"/>.
/// </summary>
public sealed class BundledCatalogSource : ICatalogSource
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _directory;
    private readonly ILogger<BundledCatalogSource> _log;

    public BundledCatalogSource(string directory, ILogger<BundledCatalogSource> log)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _log = log;
    }

    public string Name => "bundled";

    public async Task<IParameterCatalog?> TryLoadAsync(string deviceTypeId, string deviceVersion, CancellationToken ct = default)
    {
        if (!Directory.Exists(_directory))
        {
            _log.LogDebug("Bundled catalog directory {Dir} does not exist.", _directory);
            return null;
        }

        var path = FindFile(deviceTypeId, deviceVersion);
        if (path is null)
            return null;

        await using var stream = File.OpenRead(path);
        var file = await JsonSerializer.DeserializeAsync<CatalogFile>(stream, JsonOptions, ct);
        if (file is null)
        {
            _log.LogWarning("Bundled catalog {Path} deserialized to null.", path);
            return null;
        }

        return file.ToCatalog();
    }

    private string? FindFile(string deviceTypeId, string deviceVersion)
    {
        var exact = Path.Combine(_directory, $"{deviceTypeId}_{deviceVersion}.json");
        if (File.Exists(exact))
            return exact;

        var versionless = Path.Combine(_directory, $"{deviceTypeId}.json");
        return File.Exists(versionless) ? versionless : null;
    }
}
