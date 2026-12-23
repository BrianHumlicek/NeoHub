using DSC.TLink.DLSProNet;
using Microsoft.Extensions.Logging;

namespace NeoHub.Services.DLSProNet;

/// <summary>
/// Reads the device archives from a DLS install (the copyrighted OEM parameter data), indexing
/// them and resolving a connected panel to the archive that describes it, then loading that
/// archive's option map and option graph. This is one of the Installer Console's data sources: it
/// reads the user's own install at runtime and nothing here is redistributed by NeoHub.
/// </summary>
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
        return DlsOptionMapReader.Parse(bytes);
    }

    public async Task<DlsDeviceOptions?> LoadDeviceOptionsAsync(DlsArchiveEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            var bytes = await File.ReadAllBytesAsync(entry.FilePath, ct);
            return DlsDeviceOptionsReader.Parse(bytes);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not read the option graph from {Archive}: {Message}.",
                entry.FileName, ex.Message);
            return null;
        }
    }

    public async Task<DlsOptionTree?> LoadOptionTreeAsync(DlsArchiveEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // The ViewDevice archive is named by the device's name + version + variant (e.g.
        // "SCW9057_v1.0CP-01.vin"), unlike the hex-named .com.vin. Try the variant-specific view first,
        // then the base view, since a variant may reuse the base .vin.
        var candidates = new[]
        {
            $"{entry.DeviceType}_{entry.DeviceVersion}{entry.DeviceVariant}.vin",
            $"{entry.DeviceType}_{entry.DeviceVersion}.vin",
        };

        foreach (var name in candidates)
        {
            var path = FindFile(name);
            if (path is null)
                continue;
            try
            {
                var bytes = await File.ReadAllBytesAsync(path, ct);
                return DlsViewDeviceReader.Parse(bytes);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not read the option tree from {View}: {Message}.", name, ex.Message);
                return null;
            }
        }

        _log.LogInformation("No ViewDevice (.vin) found for {Device} ({Type} {Version}{Variant}).",
            entry.FileName, entry.DeviceType, entry.DeviceVersion, entry.DeviceVariant);
        return null;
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
                var device = DlsDeviceReader.Parse(File.ReadAllBytes(path));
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
