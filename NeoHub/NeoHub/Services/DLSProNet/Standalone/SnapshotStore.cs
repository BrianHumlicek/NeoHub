using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeoHub.Services.DLSProNet.Standalone;

/// <summary>
/// The imported-device store in the user's data directory: a single <c>index.json</c> manifest plus a
/// <c>blobs/</c> folder of content-addressed, gzipped device payloads. This is the native store the
/// "import from DLS" feature writes and the standalone readers read, so NeoHub can run with the DLS
/// install gone. Because blobs are named by the SHA-256 of their content, a model's market/approval
/// variants (which share a section map, graph and choice set) collapse to one blob — the store is small
/// and de-duplicated. The same folder is also the bundle format a prebuilt catalog could ship or be
/// served in: this store reads a folder it did not write.
/// </summary>
public sealed class SnapshotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _dir;
    private readonly string _indexPath;
    private readonly string _blobsDir;

    private readonly object _indexLock = new();
    private SnapshotIndex? _indexCache;
    private int _indexCacheGeneration = -1;

    private readonly ConcurrentDictionary<string, DevicePayload?> _payloadCache = new();
    private int _payloadCacheGeneration = -1;

    private volatile bool _hasData;

    public SnapshotStore(string directory)
    {
        _dir = directory;
        _indexPath = Path.Combine(_dir, "index.json");
        _blobsDir = Path.Combine(_dir, "blobs");
        _hasData = Compute();
    }

    /// <summary>True when an imported index with at least one device is present (cached; see <see cref="Refresh"/>).</summary>
    public bool HasData => _hasData;

    /// <summary>True when there is an import, but in a layout this version does not read.</summary>
    public bool IsOutdated => !_hasData && File.Exists(_indexPath);

    /// <summary>Bumped whenever the store may have changed, so readers and caches rebuild.</summary>
    public int Generation { get; private set; }

    /// <summary>Re-evaluate <see cref="HasData"/> and bump <see cref="Generation"/> after writing.</summary>
    public void Refresh()
    {
        lock (_indexLock)
        {
            _indexCache = null;
            _indexCacheGeneration = -1;
        }
        _payloadCache.Clear();
        _payloadCacheGeneration = -1;
        Generation++;
        _hasData = Compute();
    }

    private bool Compute() => File.Exists(_indexPath) && GetIndex().Devices.Count > 0;

    /// <summary>The parsed manifest (cached per <see cref="Generation"/>; empty if missing or unreadable).</summary>
    internal SnapshotIndex GetIndex()
    {
        lock (_indexLock)
        {
            if (_indexCache is not null && _indexCacheGeneration == Generation)
                return _indexCache;

            _indexCache = ReadIndexFile() ?? new SnapshotIndex { Devices = new() };
            _indexCacheGeneration = Generation;
            return _indexCache;
        }
    }

    private SnapshotIndex? ReadIndexFile()
    {
        try
        {
            if (!File.Exists(_indexPath))
                return null;
            using var stream = File.OpenRead(_indexPath);
            var index = JsonSerializer.Deserialize<SnapshotIndex>(stream, JsonOptions);
            // Accept only the current layout; an older/newer store is treated as "no data" and a
            // re-import rewrites it. There is nothing precious to migrate.
            if (index is null || index.SchemaVersion != SnapshotIndex.CurrentSchemaVersion)
                return null;
            return index;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Remove the whole store (index + blobs, and any stray older-format files) for a clean import.</summary>
    internal void Clear()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    internal void WriteIndex(SnapshotIndex index)
    {
        Directory.CreateDirectory(_dir);
        using var stream = File.Create(_indexPath);
        JsonSerializer.Serialize(stream, index, JsonOptions);
    }

    /// <summary>
    /// Write a payload blob (gzipped JSON) under its content hash and return the hash. Identical content
    /// produces the same name, so a blob already present is not rewritten — that is the de-duplication.
    /// </summary>
    internal string WritePayloadBlob(DevicePayload payload)
    {
        Directory.CreateDirectory(_blobsDir);
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var sha = Convert.ToHexString(SHA256.HashData(json)).ToLowerInvariant();
        var path = BlobPath(sha);
        if (!File.Exists(path))
        {
            using var fs = File.Create(path);
            using var gz = new GZipStream(fs, CompressionLevel.Optimal);
            gz.Write(json, 0, json.Length);
        }
        return sha;
    }

    /// <summary>Read and cache a payload blob by its content hash (cache cleared on <see cref="Generation"/> change).</summary>
    internal DevicePayload? GetPayload(string sha)
    {
        if (_payloadCacheGeneration != Generation)
        {
            _payloadCache.Clear();
            _payloadCacheGeneration = Generation;
        }
        return _payloadCache.GetOrAdd(sha, ReadPayloadBlob);
    }

    private DevicePayload? ReadPayloadBlob(string sha)
    {
        try
        {
            var path = BlobPath(sha);
            if (!File.Exists(path))
                return null;
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            return JsonSerializer.Deserialize<DevicePayload>(gz, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private string BlobPath(string sha) => Path.Combine(_blobsDir, $"{sha}.json.gz");
}
