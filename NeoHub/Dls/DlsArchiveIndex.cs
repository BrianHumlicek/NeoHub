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

    public DlsArchiveMatch? ResolveBest(DeviceHeader header) =>
        ResolveBest(Entries, header);

    /// <summary>Pure candidate filter: every entry whose device type id matches.</summary>
    public static IReadOnlyList<DlsArchiveEntry> FindCandidates(
        IReadOnlyList<DlsArchiveEntry> entries, ushort deviceType) =>
        entries.Where(e => e.DeviceTypeId == deviceType).ToList();

    /// <inheritdoc cref="ResolveBest(IReadOnlyList{DlsArchiveEntry}, ushort, byte, byte)"/>
    public static DlsArchiveMatch? ResolveBest(IReadOnlyList<DlsArchiveEntry> entries, DeviceHeader header) =>
        ResolveBest(entries, header.DeviceType, header.SoftwareVersion, header.ApprovalID);

    // tblDevice.fldDeviceApprovalID of every CP-01 (SIA false-alarm-reduction) variant in the DLS database.
    private const byte Cp01Approval = 2;

    /// <summary>
    /// Pure best-match: device type, then software version, then variant. A header's software version is
    /// the archive's version id (confirmed on captures: a TL280 reports 0x54 = v5.4, an HS2032 0x13 =
    /// v1.3). With no archive for that version, the newest older one is used, else the oldest, and the
    /// match is marked inexact. Among variants, approval 2 selects CP-01; otherwise the general variant
    /// is preferred over customer-specific ones. Null only when no archive has the type.
    /// </summary>
    public static DlsArchiveMatch? ResolveBest(
        IReadOnlyList<DlsArchiveEntry> entries, ushort deviceType, byte softwareVersion, byte approvalId = 0)
    {
        var candidates = FindCandidates(entries, deviceType);
        if (candidates.Count == 0)
            return null;

        var atOrBelow = candidates.Where(e => e.DeviceVersionId <= softwareVersion).ToList();
        byte version = atOrBelow.Count > 0
            ? atOrBelow.Max(e => e.DeviceVersionId)
            : candidates.Min(e => e.DeviceVersionId);

        var entry = candidates
            .Where(e => e.DeviceVersionId == version)
            .OrderBy(e => VariantRank(e.DeviceVariant, approvalId))
            .ThenBy(e => e.DeviceVariant, StringComparer.OrdinalIgnoreCase)
            .First();
        return new DlsArchiveMatch(entry, version == softwareVersion);
    }

    private static int VariantRank(string? variant, byte approvalId)
    {
        bool cp01 = string.Equals(variant, "CP-01", StringComparison.OrdinalIgnoreCase);
        if (cp01)
            return approvalId == Cp01Approval ? 0 : 3;
        return variant is null or "" or "STND" or "NA" ? 1 : 2;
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
