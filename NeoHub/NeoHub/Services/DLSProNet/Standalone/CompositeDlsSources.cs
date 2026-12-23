using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet.Standalone;

/// <summary>
/// The <see cref="IDlsArchiveIndex"/> the app binds to: it serves imported snapshots once any exist,
/// and otherwise the live DLS install. The switch is by the store's <see cref="SnapshotStore.HasData"/>,
/// re-checked per call, so running an import makes the app standalone without a restart.
/// </summary>
public sealed class CompositeArchiveIndex : IDlsArchiveIndex
{
    private readonly SnapshotStore _store;
    private readonly IDlsArchiveIndex _snapshot;
    private readonly IDlsArchiveIndex _live;

    public CompositeArchiveIndex(SnapshotStore store, IDlsArchiveIndex snapshot, IDlsArchiveIndex live)
    {
        _store = store;
        _snapshot = snapshot;
        _live = live;
    }

    private IDlsArchiveIndex Active => _store.HasData ? _snapshot : _live;

    public IReadOnlyList<DlsArchiveEntry> Entries => Active.Entries;
    public IReadOnlyList<DlsArchiveEntry> FindCandidates(ushort deviceType) => Active.FindCandidates(deviceType);
    public DlsArchiveEntry? ResolveBest(DeviceHeader header) => Active.ResolveBest(header);
    public Task<DlsOptionMap?> LoadSectionMapAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
        Active.LoadSectionMapAsync(entry, ct);
    public Task<DlsDeviceOptions?> LoadDeviceOptionsAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
        Active.LoadDeviceOptionsAsync(entry, ct);
    public Task<DlsOptionTree?> LoadOptionTreeAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
        Active.LoadOptionTreeAsync(entry, ct);
}

/// <summary>
/// The <see cref="IDlsLabelSource"/> the app binds to: imported snapshots once any exist, otherwise
/// the live DLS label database. Same per-call switch as <see cref="CompositeArchiveIndex"/>.
/// </summary>
public sealed class CompositeLabelSource : IDlsLabelSource
{
    private readonly SnapshotStore _store;
    private readonly IDlsLabelSource _snapshot;
    private readonly IDlsLabelSource _live;

    public CompositeLabelSource(SnapshotStore store, IDlsLabelSource snapshot, IDlsLabelSource live)
    {
        _store = store;
        _snapshot = snapshot;
        _live = live;
    }

    private IDlsLabelSource Active => _store.HasData ? _snapshot : _live;

    public bool IsAvailable => Active.IsAvailable;
    public Task<IReadOnlyList<DlsSelectionChoice>?> GetSelectionChoicesAsync(
        DlsArchiveEntry device, OptionId id, CancellationToken ct = default) =>
        Active.GetSelectionChoicesAsync(device, id, ct);
    public Task<string?> GetDeviceLabelAsync(DlsArchiveEntry device, CancellationToken ct = default) =>
        Active.GetDeviceLabelAsync(device, ct);
    public Task<IReadOnlyDictionary<uint, string>> GetPhrasesAsync(
        DlsArchiveEntry device, IReadOnlyCollection<uint> phraseIds, CancellationToken ct = default) =>
        Active.GetPhrasesAsync(device, phraseIds, ct);
}
