using System.Collections.Concurrent;
using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet.Standalone;

/// <summary>
/// An <see cref="IDlsLabelSource"/> served from the imported store instead of the live DLS database.
/// Each device's payload already holds its resolved selection choices, and its display name is in the
/// index entry, so a lookup is a dictionary hit — the device identity was resolved once, at import time.
/// The identity index and per-payload choice dictionaries are cached and rebuilt when the store changes.
/// </summary>
public sealed class SnapshotLabelSource : IDlsLabelSource
{
    private readonly SnapshotStore _store;
    private readonly object _lock = new();
    private int _builtGeneration = -1;
    private Dictionary<DeviceKey, DeviceEntry> _byIdentity = new();

    // Choice lookups keyed by payload hash, so variants that share a payload share the dictionary.
    private readonly ConcurrentDictionary<string, Dictionary<OptionId, IReadOnlyList<DlsSelectionChoice>>> _choiceCache = new();
    private int _choiceCacheGeneration = -1;

    public SnapshotLabelSource(SnapshotStore store) => _store = store;

    public bool IsAvailable => _store.HasData;

    public Task<IReadOnlyList<DlsSelectionChoice>?> GetSelectionChoicesAsync(
        DlsArchiveEntry device, OptionId id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(id);

        var entry = Resolve(device);
        if (entry is null)
            return Task.FromResult<IReadOnlyList<DlsSelectionChoice>?>(null);

        var choices = GetChoiceLookup(entry.PayloadRef);
        if (!choices.TryGetValue(id, out var result))
            return Task.FromResult<IReadOnlyList<DlsSelectionChoice>?>(null);
        return Task.FromResult<IReadOnlyList<DlsSelectionChoice>?>(result);
    }

    public Task<string?> GetDeviceLabelAsync(DlsArchiveEntry device, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        return Task.FromResult(Resolve(device)?.Label);
    }

    public Task<IReadOnlyDictionary<uint, string>> GetPhrasesAsync(
        DlsArchiveEntry device, IReadOnlyCollection<uint> phraseIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        var empty = (IReadOnlyDictionary<uint, string>)new Dictionary<uint, string>();

        var entry = Resolve(device);
        if (entry is null || phraseIds is null || phraseIds.Count == 0)
            return Task.FromResult(empty);

        var all = _store.GetPayload(entry.PayloadRef)?.Phrases;
        if (all is null || all.Count == 0)
            return Task.FromResult(empty);

        var result = new Dictionary<uint, string>();
        foreach (var id in phraseIds)
            if (id != 0 && all.TryGetValue(id, out var text))
                result[id] = text;
        return Task.FromResult((IReadOnlyDictionary<uint, string>)result);
    }

    private DeviceEntry? Resolve(DlsArchiveEntry device)
    {
        EnsureBuilt();
        return _byIdentity.TryGetValue(SnapshotMapping.KeyOf(device), out var entry) ? entry : null;
    }

    private Dictionary<OptionId, IReadOnlyList<DlsSelectionChoice>> GetChoiceLookup(string payloadRef)
    {
        if (_choiceCacheGeneration != _store.Generation)
        {
            _choiceCache.Clear();
            _choiceCacheGeneration = _store.Generation;
        }

        return _choiceCache.GetOrAdd(payloadRef, sha =>
        {
            var lookup = new Dictionary<OptionId, IReadOnlyList<DlsSelectionChoice>>();
            var payload = _store.GetPayload(sha);
            if (payload is not null)
            {
                foreach (var set in payload.Choices)
                {
                    var option = SnapshotMapping.FromDto(set.Option);
                    lookup[option] = set.Values
                        .Select(v => new DlsSelectionChoice(v.Value, v.Label))
                        .ToList();
                }
            }
            return lookup;
        });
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
            _byIdentity = index.Devices
                .GroupBy(SnapshotMapping.KeyOf)
                .ToDictionary(g => g.Key, g => g.First());
            _builtGeneration = _store.Generation;
        }
    }
}
