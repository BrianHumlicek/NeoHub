using DSC.TLink.DLSProNet;
using Microsoft.Extensions.Logging;

namespace NeoHub.Services.DLSProNet;

/// <summary>
/// One device archive (a <c>.com.vin</c>) as indexed from a DLS install: its identity and the
/// option-map files it references. Built from the archive header (<see cref="DlsDevice"/>) plus
/// the file's location, so a connected panel can be matched to the archive that describes it.
/// </summary>
public sealed record DlsArchiveEntry
{
    public required string FileName { get; init; }
    public required string FilePath { get; init; }
    public required ushort DeviceTypeId { get; init; }
    public required byte DeviceVersionId { get; init; }
    public required string DeviceVariant { get; init; }
    public required string DeviceType { get; init; }
    public required string DeviceVersion { get; init; }
    public required string DeviceProtocol { get; init; }

    /// <summary>The section-number option map (<c>.sec.bin</c>) this device uses, if any.</summary>
    public string? SectionNumberMapName { get; init; }

    /// <summary>The linear-address option map (<c>.map.bin</c>) this device uses, if any.</summary>
    public string? AddressMapName { get; init; }

    /// <summary>The sections file this device uses, if any.</summary>
    public string? SectionsFileName { get; init; }
}

/// <summary>
/// Indexes the device archives in a DLS install and resolves a connected panel to the archive
/// that describes it, then loads that archive's option map. The index is built once from the
/// archive headers; resolution and map loading read the install on demand.
/// </summary>
public interface IDlsArchiveIndex
{
    /// <summary>Every archive found under the configured directory (empty when none is configured).</summary>
    IReadOnlyList<DlsArchiveEntry> Entries { get; }

    /// <summary>All archives for a given device type id, for the caller to choose among.</summary>
    IReadOnlyList<DlsArchiveEntry> FindCandidates(ushort deviceType);

    /// <summary>
    /// The single best archive for a connected panel, or null when none matches the device type
    /// or when several candidates remain (the caller should then present
    /// <see cref="FindCandidates(ushort)"/> for an explicit choice).
    /// </summary>
    DlsArchiveEntry? ResolveBest(DeviceHeader header);

    /// <summary>
    /// Load and parse the section-number option map (<c>.sec.bin</c>) the entry references, or
    /// null when the entry names none or the file is not found under the install.
    /// </summary>
    Task<DlsOptionMap?> LoadSectionMapAsync(DlsArchiveEntry entry, CancellationToken ct = default);
}

/// <inheritdoc />
public sealed class DlsArchiveIndex : IDlsArchiveIndex
{
    private readonly string? _archivesDirectory;
    private readonly ILogger<DlsArchiveIndex> _log;
    private readonly Lazy<IReadOnlyList<DlsArchiveEntry>> _entries;

    public DlsArchiveIndex(string? archivesDirectory, ILogger<DlsArchiveIndex> log)
    {
        _archivesDirectory = archivesDirectory;
        _log = log;
        _entries = new Lazy<IReadOnlyList<DlsArchiveEntry>>(BuildEntries);
    }

    public IReadOnlyList<DlsArchiveEntry> Entries => _entries.Value;

    public IReadOnlyList<DlsArchiveEntry> FindCandidates(ushort deviceType) =>
        FindCandidates(Entries, deviceType);

    public DlsArchiveEntry? ResolveBest(DeviceHeader header) =>
        ResolveBest(Entries, header.DeviceType, header.SoftwareVersion);

    /// <summary>Pure candidate filter: every entry whose device type id matches.</summary>
    public static IReadOnlyList<DlsArchiveEntry> FindCandidates(
        IReadOnlyList<DlsArchiveEntry> entries, ushort deviceType) =>
        entries.Where(e => e.DeviceTypeId == deviceType).ToList();

    /// <summary>
    /// Pure best-match: the one entry for the device type, narrowing by the panel's software
    /// version when several archives share the type, and collapsing archives that differ only by
    /// market/approval variant but reference the same section map. Returns null when nothing
    /// matches the type or genuinely distinct maps remain.
    /// </summary>
    /// <remarks>
    /// The panel reports a software version/revision while an archive carries a single version
    /// id; the exact relationship is not yet pinned, so the software version is used only to
    /// narrow an otherwise ambiguous set. In a real install most ties are variants of one model
    /// (NA, CP-01, STND, …) that share a single <c>.sec.bin</c>, so those resolve; cases that
    /// still point at different maps are left to an explicit choice over
    /// <see cref="FindCandidates(ushort)"/>.
    /// </remarks>
    public static DlsArchiveEntry? ResolveBest(
        IReadOnlyList<DlsArchiveEntry> entries, ushort deviceType, byte softwareVersion)
    {
        var candidates = FindCandidates(entries, deviceType);
        if (candidates.Count == 0)
            return null;

        var narrowed = candidates;
        if (candidates.Count > 1)
        {
            var byVersion = candidates.Where(e => e.DeviceVersionId == softwareVersion).ToList();
            if (byVersion.Count > 0)
                narrowed = byVersion;
        }

        if (narrowed.Count == 1)
            return narrowed[0];

        // Several remain, typically only market/approval variants. If they all reference the same
        // section map they are equivalent for reading and writing options, so take the first.
        var distinctMaps = narrowed
            .Select(e => e.SectionNumberMapName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        return distinctMaps == 1 ? narrowed[0] : null;
    }

    public async Task<DlsOptionMap?> LoadSectionMapAsync(DlsArchiveEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrEmpty(entry.SectionNumberMapName))
            return null;

        var path = FindFile(entry.SectionNumberMapName);
        if (path is null)
        {
            _log.LogWarning("Section map {Map} for {Device} was not found under the archives directory.",
                entry.SectionNumberMapName, entry.FileName);
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(path, ct);
        return DlsOptionMap.Parse(bytes);
    }

    private IReadOnlyList<DlsArchiveEntry> BuildEntries()
    {
        var entries = new List<DlsArchiveEntry>();
        if (string.IsNullOrEmpty(_archivesDirectory) || !Directory.Exists(_archivesDirectory))
        {
            _log.LogInformation("No DLS archives directory configured or it does not exist; archive index is empty.");
            return entries;
        }

        foreach (var path in Directory.EnumerateFiles(_archivesDirectory, "*.com.vin", SearchOption.AllDirectories))
        {
            try
            {
                var device = DlsDevice.Parse(File.ReadAllBytes(path));
                entries.Add(new DlsArchiveEntry
                {
                    FileName = Path.GetFileName(path),
                    FilePath = path,
                    DeviceTypeId = device.DeviceTypeId,
                    DeviceVersionId = device.DeviceVersionId,
                    DeviceVariant = device.DeviceVariant,
                    DeviceType = device.DeviceType,
                    DeviceVersion = device.DeviceVersion,
                    DeviceProtocol = device.DeviceProtocol,
                    SectionNumberMapName = device.SectionNumberMapName,
                    AddressMapName = device.AddressMapName,
                    SectionsFileName = device.SectionsFileName,
                });
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Skipping device archive {Path}: {Message}.", path, ex.Message);
            }
        }

        _log.LogInformation("Indexed {Count} device archives under {Dir}.", entries.Count, _archivesDirectory);
        return entries;
    }

    private string? FindFile(string fileName)
    {
        if (string.IsNullOrEmpty(_archivesDirectory) || !Directory.Exists(_archivesDirectory))
            return null;

        return Directory.EnumerateFiles(_archivesDirectory, fileName, SearchOption.AllDirectories).FirstOrDefault();
    }
}
