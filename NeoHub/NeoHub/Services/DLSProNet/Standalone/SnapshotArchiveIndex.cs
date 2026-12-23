using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet.Standalone;

/// <summary>
/// An <see cref="IDlsArchiveIndex"/> served from the imported store instead of a live DLS install.
/// The entry list comes from <c>index.json</c>; each device's option map and graph are rebuilt from its
/// content-addressed payload blob, so the Installer Console (and live panel reads/writes) work with the
/// DLS install gone. Candidate and best-match resolution reuse <see cref="DlsArchiveIndex"/>'s pure
/// logic over the snapshot entries. Resolving a device is one hop: entry identity → payload hash → blob.
/// </summary>
public sealed class SnapshotArchiveIndex : IDlsArchiveIndex
{
    private readonly SnapshotStore _store;
    private readonly object _lock = new();
    private int _builtGeneration = -1;
    private IReadOnlyList<DlsArchiveEntry> _entries = Array.Empty<DlsArchiveEntry>();
    private Dictionary<DeviceKey, DeviceEntry> _byIdentity = new();

    public SnapshotArchiveIndex(SnapshotStore store) => _store = store;

    public IReadOnlyList<DlsArchiveEntry> Entries
    {
        get { EnsureBuilt(); return _entries; }
    }

    public IReadOnlyList<DlsArchiveEntry> FindCandidates(ushort deviceType) =>
        DlsArchiveIndex.FindCandidates(Entries, deviceType);

    public DlsArchiveEntry? ResolveBest(DeviceHeader header) =>
        DlsArchiveIndex.ResolveBest(Entries, header.DeviceType, header.SoftwareVersion);

    public Task<DlsOptionMap?> LoadSectionMapAsync(DlsArchiveEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var payload = ResolvePayload(entry);
        return Task.FromResult(payload is null ? null : SnapshotMapping.ToOptionMap(payload));
    }

    public Task<DlsDeviceOptions?> LoadDeviceOptionsAsync(DlsArchiveEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var payload = ResolvePayload(entry);
        return Task.FromResult<DlsDeviceOptions?>(
            payload is null ? null : SnapshotMapping.ToDeviceOptions(payload.Graph));
    }

    public Task<DlsOptionTree?> LoadOptionTreeAsync(DlsArchiveEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var payload = ResolvePayload(entry);
        return Task.FromResult(payload?.Tree is null ? null : SnapshotMapping.FromDto(payload.Tree));
    }

    private DevicePayload? ResolvePayload(DlsArchiveEntry entry)
    {
        EnsureBuilt();
        return _byIdentity.TryGetValue(SnapshotMapping.KeyOf(entry), out var device)
            ? _store.GetPayload(device.PayloadRef)
            : null;
    }

    private void EnsureBuilt()
    {
        if (_builtGeneration == _store.Generation)
            return;

        lock (_lock)
        {
            if (_builtGeneration == _store.Generation)
                return;

            var index = _store.GetIndex();
            _entries = index.Devices.Select(SnapshotMapping.ToEntry).ToList();
            _byIdentity = index.Devices
                .GroupBy(SnapshotMapping.KeyOf)
                .ToDictionary(g => g.Key, g => g.First());
            _builtGeneration = _store.Generation;
        }
    }
}
