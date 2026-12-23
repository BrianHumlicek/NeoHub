using DSC.TLink.DLSProNet;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Services.DLSProNet;
using NeoHub.Services.DLSProNet.Standalone;
using Xunit;

namespace NeoHub.Tests;

/// <summary>
/// End-to-end for "import from DLS": run the importer over fake live sources into a real on-disk
/// snapshot store, then read the data back through the standalone readers and assert the option map,
/// typed graph, selection choices and device label all reconstruct. All data is synthetic.
/// </summary>
public sealed class DlsSnapshotImportTests : IDisposable
{
    private readonly string _dir;

    public DlsSnapshotImportTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "neohub-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static readonly OptionId Sel = new() { CategoryId = 10, TypeId = 4 };
    private static readonly OptionId Bool = new() { CategoryId = 2, TypeId = 5 };

    private static DlsArchiveEntry LiveEntry => new()
    {
        FileName = "0059_11NA.com.vin",
        FilePath = "live/0059_11NA.com.vin",
        DeviceTypeId = 0x59,
        DeviceVersionId = 0x11,
        DeviceVariant = "NA",
        DeviceType = "SCW9057",
        DeviceVersion = "v1.1",
        DeviceProtocol = "SectionNumber",
        SectionNumberMapName = "map.sec.bin",
    };

    private static DlsOptionMap LiveMap => new()
    {
        UploadCommand = 241,
        DownloadCommand = 242,
        DataResponseCommand = 241,
        IsDefaultCommand = 243,
        ResetToDefaultCommand = 244,
        IsDefaultResponseCommand = 243,
        SectionNumberPrefix = "851",
        Options = new[]
        {
            new OptionSectionMap
            {
                Option = Sel,
                Sections = new[]
                {
                    new MappedSection
                    {
                        SectionNumbers = new ushort[] { 100 },
                        Index = 1,
                        ModuleNumber = 2,
                        Virtual = false,
                        Length = 1,
                        Mask = new byte[] { 0x0F },
                    },
                },
                Transforms = new[]
                {
                    new DlsByteTransform
                    {
                        Kind = DlsByteTransformKind.Substitute,
                        From = new[] { new byte[] { 0, 1 } },
                        To = new[] { new byte[] { 3, 7 } },
                    },
                },
            },
            new OptionSectionMap
            {
                Option = Bool,
                Sections = new[]
                {
                    new MappedSection { SectionNumbers = new ushort[] { 101 }, Length = 1 },
                },
            },
        },
    };

    private static DlsDeviceOptions LiveOptions => new()
    {
        Options = new[]
        {
            new DlsOption { Option = Sel, DataType = DlsOptionDataType.Selection, NumberType = DlsNumberType.ByteType },
            new DlsOption { Option = Bool, DataType = DlsOptionDataType.Bool, BoolStates = new(new byte[] { 0 }, new byte[] { 0xAA }, true) },
        },
    };

    [Fact]
    public async Task Import_then_read_back_reconstructs_map_graph_choices_and_label()
    {
        var store = new SnapshotStore(Path.Combine(_dir, "dls-import"));
        Assert.False(store.HasData);

        var liveArchive = new FakeArchive(LiveEntry, LiveMap, LiveOptions);
        var liveLabels = new FakeLabels("My Panel", new()
        {
            [Sel] = new[] { new DlsSelectionChoice(0, "Off"), new DlsSelectionChoice(1, "On") },
        });

        var importer = new DlsSnapshotImporter(liveArchive, liveLabels, store, NullLogger<DlsSnapshotImporter>.Instance);
        Assert.True(importer.CanImport);

        var result = await importer.ImportAllAsync();
        Assert.Equal(1, result.Imported);
        Assert.Equal(0, result.Skipped);
        Assert.True(store.HasData);

        // Archive index reconstructed from the snapshot.
        var snapArchive = new SnapshotArchiveIndex(store);
        var entry = Assert.Single(snapArchive.Entries);
        Assert.Equal((ushort)0x59, entry.DeviceTypeId);
        Assert.Equal((byte)0x11, entry.DeviceVersionId);
        Assert.Equal("NA", entry.DeviceVariant);
        Assert.Single(snapArchive.FindCandidates(0x59));

        var map = await snapArchive.LoadSectionMapAsync(entry);
        Assert.NotNull(map);
        Assert.Equal((ushort)241, map!.UploadCommand);
        Assert.Equal((ushort)244, map.ResetToDefaultCommand);
        Assert.Equal("851", map.SectionNumberPrefix);
        Assert.Equal(2, map.Options.Count);
        var selMap = map.Options.Single(o => o.Option.CategoryId == 10);
        Assert.Equal((ushort)100, selMap.Sections[0].SectionNumbers[0]);
        Assert.Equal((byte)2, selMap.Sections[0].ModuleNumber);
        Assert.Equal(new byte[] { 0x0F }, selMap.Sections[0].Mask);

        var graph = await snapArchive.LoadDeviceOptionsAsync(entry);
        Assert.NotNull(graph);
        var selOpt = graph!.Options.Single(o => o.Option.CategoryId == 10);
        Assert.Equal(DlsOptionDataType.Selection, selOpt.DataType);
        Assert.Equal(DlsNumberType.ByteType, selOpt.NumberType);
        Assert.Equal(new byte[] { 7 }, selMap.ToSectionBytes(new byte[] { 1 }));
        var boolOpt = graph.Options.Single(o => o.Option.CategoryId == 2);
        Assert.Equal(new byte[] { 0xAA }, boolOpt.BoolStates!.Off);

        // Label source reconstructed from the snapshot.
        var snapLabels = new SnapshotLabelSource(store);
        Assert.True(snapLabels.IsAvailable);
        var choices = await snapLabels.GetSelectionChoicesAsync(entry, Sel);
        Assert.NotNull(choices);
        Assert.Equal(new[] { 0L, 1L }, choices!.Select(c => c.Value));
        Assert.Equal(new[] { "Off", "On" }, choices.Select(c => c.Label));
        Assert.Null(await snapLabels.GetSelectionChoicesAsync(entry, Bool)); // not a selection
        Assert.Equal("My Panel", await snapLabels.GetDeviceLabelAsync(entry));
    }

    [Fact]
    public async Task Composite_sources_prefer_snapshots_once_imported()
    {
        var store = new SnapshotStore(Path.Combine(_dir, "dls-import"));
        var live = new FakeArchive(LiveEntry, LiveMap, LiveOptions);
        var liveLabels = new FakeLabels("Live Only", new());
        var snapArchive = new SnapshotArchiveIndex(store);
        var snapLabels = new SnapshotLabelSource(store);

        var archive = new CompositeArchiveIndex(store, snapArchive, live);
        var labels = new CompositeLabelSource(store, snapLabels, liveLabels);

        // Before import: live is served (its label source reports a live label).
        Assert.False(store.HasData);
        Assert.Equal("Live Only", await labels.GetDeviceLabelAsync(LiveEntry));
        Assert.Single(archive.Entries);

        // After import: the snapshot is served.
        var importer = new DlsSnapshotImporter(live, liveLabels, store, NullLogger<DlsSnapshotImporter>.Instance);
        await importer.ImportAllAsync();

        Assert.True(store.HasData);
        var entry = Assert.Single(archive.Entries);          // now from the snapshot index
        Assert.NotNull(await archive.LoadSectionMapAsync(entry));
    }

    [Fact]
    public async Task Variants_with_identical_content_share_one_blob()
    {
        var store = new SnapshotStore(Path.Combine(_dir, "dls-import"));

        // Two market/approval variants of the same type+version, identical map/graph/choices.
        var na = Variant("NA");
        var eu = Variant("EU");
        var live = new MultiArchive(new[] { na, eu }, LiveMap, LiveOptions);
        var liveLabels = new FakeLabels("My Panel", new()
        {
            [Sel] = new[] { new DlsSelectionChoice(0, "Off"), new DlsSelectionChoice(1, "On") },
        });

        var result = await new DlsSnapshotImporter(live, liveLabels, store, NullLogger<DlsSnapshotImporter>.Instance)
            .ImportAllAsync();
        Assert.Equal(2, result.Imported);

        // Two devices in the index, but their shared payload is stored once.
        var blobs = Directory.GetFiles(Path.Combine(_dir, "dls-import", "blobs"), "*.json.gz");
        Assert.Single(blobs);

        // Both variants still resolve independently to the same reconstructed map.
        var snap = new SnapshotArchiveIndex(store);
        Assert.Equal(2, snap.Entries.Count);
        foreach (var entry in snap.Entries)
        {
            var map = await snap.LoadSectionMapAsync(entry);
            Assert.NotNull(map);
            Assert.Equal(2, map!.Options.Count);
        }
    }

    [Fact]
    public async Task Payload_blobs_are_gzipped_on_disk()
    {
        var store = new SnapshotStore(Path.Combine(_dir, "dls-import"));
        var live = new FakeArchive(LiveEntry, LiveMap, LiveOptions);
        var liveLabels = new FakeLabels("My Panel", new());
        await new DlsSnapshotImporter(live, liveLabels, store, NullLogger<DlsSnapshotImporter>.Instance)
            .ImportAllAsync();

        var blob = Assert.Single(Directory.GetFiles(Path.Combine(_dir, "dls-import", "blobs"), "*.json.gz"));
        var raw = File.ReadAllBytes(blob);

        // Gzip magic number, and the stored bytes decompress to the JSON payload.
        Assert.True(raw.Length >= 2 && raw[0] == 0x1f && raw[1] == 0x8b, "blob is not gzip-framed");
        using var fs = File.OpenRead(blob);
        using var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        var json = reader.ReadToEnd();
        Assert.Contains("commands", json);
        Assert.True(json.Length > raw.Length, "payload did not actually compress");
    }

    private static DlsArchiveEntry Variant(string variant) => new()
    {
        FileName = $"0059_11{variant}.com.vin",
        FilePath = $"live/0059_11{variant}.com.vin",
        DeviceTypeId = 0x59,
        DeviceVersionId = 0x11,
        DeviceVariant = variant,
        DeviceType = "SCW9057",
        DeviceVersion = "v1.1",
        DeviceProtocol = "SectionNumber",
        SectionNumberMapName = "map.sec.bin",
    };

    private sealed class MultiArchive : IDlsArchiveIndex
    {
        private readonly IReadOnlyList<DlsArchiveEntry> _entries;
        private readonly DlsOptionMap _map;
        private readonly DlsDeviceOptions _options;

        public MultiArchive(IReadOnlyList<DlsArchiveEntry> entries, DlsOptionMap map, DlsDeviceOptions options)
        {
            _entries = entries;
            _map = map;
            _options = options;
        }

        public IReadOnlyList<DlsArchiveEntry> Entries => _entries;
        public IReadOnlyList<DlsArchiveEntry> FindCandidates(ushort deviceType) =>
            _entries.Where(e => e.DeviceTypeId == deviceType).ToList();
        public DlsArchiveMatch? ResolveBest(DeviceHeader header) => new(_entries[0], true);
        public Task<DlsOptionMap?> LoadSectionMapAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
            Task.FromResult<DlsOptionMap?>(_map);
        public Task<DlsDeviceOptions?> LoadDeviceOptionsAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
            Task.FromResult<DlsDeviceOptions?>(_options);
        public Task<DlsOptionTree?> LoadOptionTreeAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
            Task.FromResult<DlsOptionTree?>(null);
    }

    private sealed class FakeArchive : IDlsArchiveIndex
    {
        private readonly DlsArchiveEntry _entry;
        private readonly DlsOptionMap _map;
        private readonly DlsDeviceOptions _options;

        public FakeArchive(DlsArchiveEntry entry, DlsOptionMap map, DlsDeviceOptions options)
        {
            _entry = entry;
            _map = map;
            _options = options;
        }

        public IReadOnlyList<DlsArchiveEntry> Entries => new[] { _entry };
        public IReadOnlyList<DlsArchiveEntry> FindCandidates(ushort deviceType) =>
            Entries.Where(e => e.DeviceTypeId == deviceType).ToList();
        public DlsArchiveMatch? ResolveBest(DeviceHeader header) => new(_entry, true);
        public Task<DlsOptionMap?> LoadSectionMapAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
            Task.FromResult<DlsOptionMap?>(_map);
        public Task<DlsDeviceOptions?> LoadDeviceOptionsAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
            Task.FromResult<DlsDeviceOptions?>(_options);
        public Task<DlsOptionTree?> LoadOptionTreeAsync(DlsArchiveEntry entry, CancellationToken ct = default) =>
            Task.FromResult<DlsOptionTree?>(null);
    }

    private sealed class FakeLabels : IDlsLabelSource
    {
        private readonly string? _deviceLabel;
        private readonly Dictionary<OptionId, IReadOnlyList<DlsSelectionChoice>> _choices;

        public FakeLabels(string? deviceLabel, Dictionary<OptionId, IReadOnlyList<DlsSelectionChoice>> choices)
        {
            _deviceLabel = deviceLabel;
            _choices = choices;
        }

        public bool IsAvailable => true;
        public Task<IReadOnlyList<DlsSelectionChoice>?> GetSelectionChoicesAsync(
            DlsArchiveEntry device, OptionId id, CancellationToken ct = default) =>
            Task.FromResult(_choices.TryGetValue(id, out var c) ? c : null);
        public Task<string?> GetDeviceLabelAsync(DlsArchiveEntry device, CancellationToken ct = default) =>
            Task.FromResult(_deviceLabel);
        public Task<IReadOnlyDictionary<uint, string>> GetPhrasesAsync(
            DlsArchiveEntry device, IReadOnlyCollection<uint> phraseIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<uint, string>>(new Dictionary<uint, string>());
    }
}
