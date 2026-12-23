using System.Collections.Concurrent;
using DSC.TLink.DLSProNet;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace NeoHub.Services.DLSProNet;

/// <summary>
/// Reads human-readable DLS display text from a DLS install's SQLite database (the copyrighted OEM
/// label store) and exposes it through <see cref="IDlsLabelSource"/>. Opened strictly read-only;
/// NeoHub never writes the user's install and ships none of this data.
/// </summary>
/// <remarks>
/// Schema verified against a real DLS database. An <see cref="OptionId"/> resolves to
/// <c>tblOption.fldOptionSelectionTypeID</c> (unique per option, device-independent); the choices for
/// that selection type are then read from <c>tblDeviceOptionSelectionTypeList</c> scoped to a
/// <c>fldADeviceID</c> (choice sets differ per device). The device id is resolved from the connected
/// <see cref="DlsArchiveEntry"/> via <c>tblDevice</c> (numeric <c>fldDeviceTypeID</c> + variant). Every
/// phrase resolves as <c>COALESCE(tblTranslatedPhrases.fldTranslatedPhrase, tblBasePhrases.fldBasePhrase)</c>.
/// </remarks>
public sealed class DlsSqliteLabelSource : IDlsLabelSource, IDisposable
{
    private const string SelectionTypeSql =
        "SELECT fldOptionSelectionTypeID FROM tblOption " +
        "WHERE fldACategoryID=$c AND fldCategoryIndex=$ci AND fldATypeID=$t AND fldTypeIndex=$ti " +
        "AND fldAType2ID=$t2 AND fldType2Index=$t2i AND fldPartitionIndex=$pi LIMIT 1";

    private readonly SqliteConnection _conn;
    private readonly int? _languageId;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<(ushort Type, byte Version, string Variant), long?> _deviceIdCache = new();
    private readonly ConcurrentDictionary<OptionId, long?> _selectionTypeCache = new();

    private DlsSqliteLabelSource(SqliteConnection conn, int? languageId, ILogger log)
    {
        _conn = conn;
        _languageId = languageId;
        _log = log;
    }

    /// <summary>
    /// Open the DLS label database read-only and return a reader for it, or
    /// <see cref="NullDlsLabelSource.Instance"/> when no path is configured, the file is missing, or it
    /// does not look like a DLS label store. Never throws.
    /// </summary>
    public static IDlsLabelSource Create(string? dbPath, int? languageId, ILogger log)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
        {
            log.LogInformation("No DLS label database configured or file not found; choice names are unavailable.");
            return NullDlsLabelSource.Instance;
        }

        try
        {
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadOnly,
            }.ToString();

            var conn = new SqliteConnection(cs);
            conn.Open();

            foreach (var table in new[] { "tblOption", "tblDevice", "tblDeviceOptionSelectionTypeList", "tblBasePhrases" })
            {
                if (!TableExists(conn, table))
                {
                    log.LogWarning("{Path} is not a DLS label database ({Table} is missing); choice names unavailable.", dbPath, table);
                    conn.Dispose();
                    return NullDlsLabelSource.Instance;
                }
            }

            log.LogInformation("DLS label database opened read-only from {Path}.", dbPath);
            return new DlsSqliteLabelSource(conn, languageId, log);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Could not open the DLS label database at {Path}; choice names unavailable.", dbPath);
            return NullDlsLabelSource.Instance;
        }
    }

    public bool IsAvailable => true;

    public async Task<IReadOnlyList<DlsSelectionChoice>?> GetSelectionChoicesAsync(
        DlsArchiveEntry device, OptionId id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(id);

        var deviceId = await ResolveDeviceIdAsync(device, ct);
        if (deviceId is null)
            return null;

        var selectionType = await ResolveSelectionTypeAsync(id, ct);
        if (selectionType is null or 0)
            return null;

        var phrase = PhraseExpr("bp", "tp");
        var sql =
            $"SELECT s.fldSelectionIndex, {phrase} FROM tblDeviceOptionSelectionTypeList s " +
            "JOIN tblBasePhrases bp ON bp.fldABasePhraseID = s.fldABasePhraseID " +
            TranslatedJoin("s") +
            "WHERE s.fldOptionSelectionTypeID = $sel AND s.fldADeviceID = $dev ORDER BY s.fldSelectionIndex";

        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$sel", selectionType.Value);
            cmd.Parameters.AddWithValue("$dev", deviceId.Value);
            AddLanguage(cmd);

            var choices = new List<DlsSelectionChoice>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                choices.Add(new DlsSelectionChoice(reader.GetInt64(0), reader.IsDBNull(1) ? string.Empty : reader.GetString(1)));
            return choices.Count == 0 ? null : choices;
        }
        catch (SqliteException ex)
        {
            _log.LogWarning(ex, "Selection-choice lookup failed for option {Option}.", id);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> GetDeviceLabelAsync(DlsArchiveEntry device, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        var deviceId = await ResolveDeviceIdAsync(device, ct);
        if (deviceId is null)
            return null;

        var phrase = PhraseExpr("bp", "tp");
        var sql =
            $"SELECT {phrase} FROM tblDevice d " +
            "JOIN tblBasePhrases bp ON bp.fldABasePhraseID = d.fldABasePhraseID " +
            TranslatedJoin("d") +
            "WHERE d.fldADeviceID = $dev LIMIT 1";

        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$dev", deviceId.Value);
            AddLanguage(cmd);
            var result = await cmd.ExecuteScalarAsync(ct);
            return result is string s && s.Length > 0 ? s : null;
        }
        catch (SqliteException ex)
        {
            _log.LogWarning(ex, "Device-label lookup failed for {Device}.", device.FileName);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyDictionary<uint, string>> GetPhrasesAsync(
        DlsArchiveEntry device, IReadOnlyCollection<uint> phraseIds, CancellationToken ct = default)
    {
        var result = new Dictionary<uint, string>();
        if (phraseIds is null || phraseIds.Count == 0)
            return result;

        var distinct = phraseIds.Where(id => id != 0).Distinct().ToList();
        if (distinct.Count == 0)
            return result;

        var phrase = PhraseExpr("bp", "tp");
        await _gate.WaitAsync(ct);
        try
        {
            // Chunk the id list to stay well under SQLite's parameter limit.
            const int chunk = 400;
            for (int offset = 0; offset < distinct.Count; offset += chunk)
            {
                var slice = distinct.Skip(offset).Take(chunk).ToList();
                var names = string.Join(",", slice.Select((_, i) => $"$p{i}"));
                var sql =
                    $"SELECT bp.fldABasePhraseID, {phrase} FROM tblBasePhrases bp " +
                    TranslatedJoin("bp") +
                    $"WHERE bp.fldABasePhraseID IN ({names})";

                using var cmd = _conn.CreateCommand();
                cmd.CommandText = sql;
                for (int i = 0; i < slice.Count; i++)
                    cmd.Parameters.AddWithValue($"$p{i}", (long)slice[i]);
                AddLanguage(cmd);

                using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var id = (uint)reader.GetInt64(0);
                    if (!reader.IsDBNull(1))
                    {
                        var text = reader.GetString(1);
                        if (text.Length > 0) result[id] = text;
                    }
                }
            }
            return result;
        }
        catch (SqliteException ex)
        {
            _log.LogWarning(ex, "Phrase-text lookup failed.");
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Resolve the DLS internal device id (<c>fldADeviceID</c>) for the device the archive describes.
    /// This is a deterministic identity match, not a heuristic: a <c>tblDevice</c> row is keyed by
    /// <c>(fldDeviceTypeID, fldDeviceVersionID, fldDeviceVariant)</c>, and those equal the archive's
    /// <see cref="DlsArchiveEntry.DeviceTypeId"/>, <see cref="DlsArchiveEntry.DeviceVersionId"/> (the
    /// version byte, shown in the archive file name in hex) and <see cref="DlsArchiveEntry.DeviceVariant"/>.
    /// A connected panel reports the same type and version plus its market/approval in the device
    /// header, which select the same row — this is why DLS never asks the user to choose. When no exact
    /// row exists (e.g. a forward-declared version with no archive of its own), it falls back, by a
    /// defined order, to the newest same-type, same-variant row at or below that version. Null when
    /// nothing matches.
    /// </summary>
    private async Task<long?> ResolveDeviceIdAsync(DlsArchiveEntry device, CancellationToken ct)
    {
        (ushort Type, byte Version, string Variant) key =
            (device.DeviceTypeId, device.DeviceVersionId, device.DeviceVariant ?? string.Empty);
        if (_deviceIdCache.TryGetValue(key, out var cached))
            return cached;

        await _gate.WaitAsync(ct);
        try
        {
            // Exact identity match first; then a defined fallback (newest same-type/variant at or below this version).
            long? resolved = await QueryDeviceIdAsync(key.Type, key.Version, key.Variant, exact: true, ct)
                          ?? await QueryDeviceIdAsync(key.Type, key.Version, key.Variant, exact: false, ct);

            if (resolved is null)
                _log.LogInformation("No tblDevice row for device type {Type:X4} version {Ver:X2} variant {Variant}.",
                    key.Type, key.Version, string.IsNullOrEmpty(key.Variant) ? "(none)" : key.Variant);

            _deviceIdCache[key] = resolved;
            return resolved;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<long?> QueryDeviceIdAsync(ushort deviceType, byte versionId, string variant, bool exact, CancellationToken ct)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = exact
            ? "SELECT fldADeviceID FROM tblDevice " +
              "WHERE fldDeviceTypeID = $type AND fldDeviceVersionID = $ver AND fldDeviceVariant = $variant LIMIT 1"
            : "SELECT fldADeviceID FROM tblDevice " +
              "WHERE fldDeviceTypeID = $type AND fldDeviceVariant = $variant AND fldDeviceVersionID <= $ver " +
              "ORDER BY fldDeviceVersionID DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$type", (long)deviceType);
        cmd.Parameters.AddWithValue("$ver", (long)versionId);
        cmd.Parameters.AddWithValue("$variant", variant);
        var scalar = await cmd.ExecuteScalarAsync(ct);
        return scalar is null or DBNull ? null : Convert.ToInt64(scalar);
    }

    private async Task<long?> ResolveSelectionTypeAsync(OptionId id, CancellationToken ct)
    {
        if (_selectionTypeCache.TryGetValue(id, out var cached))
            return cached;

        await _gate.WaitAsync(ct);
        try
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = SelectionTypeSql;
            cmd.Parameters.AddWithValue("$c", (long)id.CategoryId);
            cmd.Parameters.AddWithValue("$ci", (long)(id.CategoryIndex ?? 0));
            cmd.Parameters.AddWithValue("$t", (long)id.TypeId);
            cmd.Parameters.AddWithValue("$ti", (long)(id.TypeIndex ?? 0));
            cmd.Parameters.AddWithValue("$t2", (long)(id.Type2Id ?? 0));
            cmd.Parameters.AddWithValue("$t2i", (long)(id.Type2Index ?? 0));
            cmd.Parameters.AddWithValue("$pi", (long)(id.PartitionIndex ?? 0));

            var scalar = await cmd.ExecuteScalarAsync(ct);
            long? value = scalar is null or DBNull ? null : Convert.ToInt64(scalar);
            _selectionTypeCache[id] = value;
            return value;
        }
        catch (SqliteException ex)
        {
            _log.LogWarning(ex, "Selection-type lookup failed for {Option}.", id);
            _selectionTypeCache[id] = null;
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string PhraseExpr(string baseAlias, string translatedAlias) =>
        _languageId is null
            ? $"{baseAlias}.fldBasePhrase"
            : $"COALESCE({translatedAlias}.fldTranslatedPhrase, {baseAlias}.fldBasePhrase)";

    private string TranslatedJoin(string phraseIdSource) =>
        _languageId is null
            ? ""
            : $"LEFT JOIN tblTranslatedPhrases tp ON tp.fldABasePhraseID = {phraseIdSource}.fldABasePhraseID AND tp.fldALanguageID = $lang ";

    private void AddLanguage(SqliteCommand cmd)
    {
        if (_languageId is not null)
            cmd.Parameters.AddWithValue("$lang", _languageId.Value);
    }

    private static bool TableExists(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$n LIMIT 1";
        cmd.Parameters.AddWithValue("$n", table);
        return cmd.ExecuteScalar() is not null;
    }

    public void Dispose()
    {
        _conn.Dispose();
        _gate.Dispose();
    }
}
