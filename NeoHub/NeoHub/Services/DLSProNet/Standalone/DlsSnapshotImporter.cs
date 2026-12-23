using DSC.TLink.DLSProNet;
using Microsoft.Extensions.Logging;

namespace NeoHub.Services.DLSProNet.Standalone;

/// <summary>Progress of an in-flight import: devices done so far, the total, and the current file.</summary>
public readonly record struct DlsImportProgress(int Done, int Total, string Current);

/// <summary>The outcome of an import run.</summary>
public readonly record struct DlsImportResult(int Imported, int Skipped, int Total);

/// <summary>
/// Copies a DLS install's device data into NeoHub's own standalone store. Reads the live DLS sources
/// (archive maps/types + the label database) through the same seams the app uses, and writes one
/// re-expressed JSON snapshot per device. After an import NeoHub serves those snapshots and needs the
/// DLS install no more.
/// </summary>
public interface IDlsImporter
{
    /// <summary>True when a live DLS install is available to import from (it has at least one archive).</summary>
    bool CanImport { get; }

    /// <summary>
    /// Import every device archive from the live DLS install into the snapshot store. Idempotent:
    /// re-running overwrites existing snapshots. Reports progress per device.
    /// </summary>
    Task<DlsImportResult> ImportAllAsync(IProgress<DlsImportProgress>? progress = null, CancellationToken ct = default);
}

public sealed class DlsSnapshotImporter : IDlsImporter
{
    private readonly IDlsArchiveIndex _liveArchive;
    private readonly IDlsLabelSource _liveLabels;
    private readonly SnapshotStore _store;
    private readonly ILogger<DlsSnapshotImporter> _log;

    public DlsSnapshotImporter(
        IDlsArchiveIndex liveArchive,
        IDlsLabelSource liveLabels,
        SnapshotStore store,
        ILogger<DlsSnapshotImporter> log)
    {
        _liveArchive = liveArchive;
        _liveLabels = liveLabels;
        _store = store;
        _log = log;
    }

    public bool CanImport => _liveArchive.Entries.Count > 0;

    public async Task<DlsImportResult> ImportAllAsync(IProgress<DlsImportProgress>? progress = null, CancellationToken ct = default)
    {
        var entries = _liveArchive.Entries;
        int done = 0, imported = 0, skipped = 0;

        // Start from a clean store so a re-import leaves no orphan blobs and no older-format files.
        _store.Clear();
        var index = new SnapshotIndex();

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new DlsImportProgress(done, entries.Count, entry.FileName));

            try
            {
                // The section map is what drives the page and live reads/writes; without it there is
                // nothing usable to snapshot for this device.
                var map = await _liveArchive.LoadSectionMapAsync(entry, ct);
                if (map is null)
                {
                    _log.LogDebug("Skipping {File}: no section map.", entry.FileName);
                    skipped++;
                    continue;
                }

                var graph = await _liveArchive.LoadDeviceOptionsAsync(entry, ct);
                var label = _liveLabels.IsAvailable ? await _liveLabels.GetDeviceLabelAsync(entry, ct) : null;
                var choices = await ResolveChoicesAsync(entry, graph, ct);
                var (tree, phrases) = await ResolveTreeAsync(entry, ct);

                var payload = new DevicePayload
                {
                    Commands = SnapshotMapping.ToCommands(map),
                    Map = SnapshotMapping.ToMapOptions(map),
                    Graph = (graph?.Options ?? Array.Empty<DlsOption>())
                        .Select(SnapshotMapping.ToDto)
                        .ToList(),
                    Choices = choices,
                    Tree = tree is null ? null : SnapshotMapping.ToDto(tree),
                    Phrases = phrases,
                };

                // Content-addressed: variants that share the same map/graph/choices reuse one blob.
                var payloadRef = _store.WritePayloadBlob(payload);
                index.Devices.Add(SnapshotMapping.ToDeviceEntry(entry, label, payloadRef));
                imported++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to import {File}: {Message}.", entry.FileName, ex.Message);
                skipped++;
            }
            finally
            {
                done++;
            }
        }

        _store.WriteIndex(index);
        _store.Refresh();
        progress?.Report(new DlsImportProgress(done, entries.Count, "Done"));
        _log.LogInformation("DLS import complete: {Imported} imported, {Skipped} skipped of {Total}.",
            imported, skipped, entries.Count);
        return new DlsImportResult(imported, skipped, entries.Count);
    }

    private async Task<(DlsOptionTree? Tree, Dictionary<uint, string> Phrases)> ResolveTreeAsync(
        DlsArchiveEntry entry, CancellationToken ct)
    {
        var tree = await _liveArchive.LoadOptionTreeAsync(entry, ct);
        if (tree is null || !_liveLabels.IsAvailable)
            return (tree, new Dictionary<uint, string>());

        // Gather the tree's node phrase ids and resolve them to text once, so the snapshot carries its
        // own labels and the page needs no live database.
        var ids = new HashSet<uint>();
        foreach (var node in tree.ByOption.Values)
        {
            if (node.ShortPhraseId != 0) ids.Add(node.ShortPhraseId);
            if (node.LongPhraseId != 0) ids.Add(node.LongPhraseId);
        }

        var resolved = await _liveLabels.GetPhrasesAsync(entry, ids, ct);
        return (tree, resolved.ToDictionary(kv => kv.Key, kv => kv.Value));
    }

    private async Task<List<SnapshotChoiceSet>> ResolveChoicesAsync(
        DlsArchiveEntry entry, DlsDeviceOptions? graph, CancellationToken ct)
    {
        var choices = new List<SnapshotChoiceSet>();
        if (!_liveLabels.IsAvailable || graph is null)
            return choices;

        foreach (var option in graph.Options)
        {
            if (option.DataType is not (DlsOptionDataType.Selection or DlsOptionDataType.Function))
                continue;

            var resolved = await _liveLabels.GetSelectionChoicesAsync(entry, option.Option, ct);
            if (resolved is null || resolved.Count == 0)
                continue;

            choices.Add(new SnapshotChoiceSet
            {
                Option = SnapshotMapping.ToDto(option.Option),
                Values = resolved.Select(c => new SnapshotChoice { Value = c.Value, Label = c.Label }).ToList(),
            });
        }
        return choices;
    }
}
