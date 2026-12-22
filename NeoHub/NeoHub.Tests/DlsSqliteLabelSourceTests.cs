using DSC.TLink.DLSProNet;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Services.DLSProNet;
using Xunit;

namespace NeoHub.Tests;

/// <summary>
/// The SQLite DLS label reader, driven against a synthetic database built with the real DLS schema.
/// Every phrase here is invented — none of DSC's text is reproduced. The schema mirrors the verified
/// chain: OptionId → tblOption.fldOptionSelectionTypeID, then (selectionType, fldADeviceID) →
/// tblDeviceOptionSelectionTypeList.fldSelectionIndex → base/translated phrase. Choices are per-device,
/// and the device is a deterministic identity match on tblDevice
/// (fldDeviceTypeID + fldDeviceVersionID + fldDeviceVariant), equal to the archive entry's
/// DeviceTypeId + DeviceVersionId + DeviceVariant.
/// </summary>
public sealed class DlsSqliteLabelSourceTests : IDisposable
{
    private readonly string _dir;

    public DlsSqliteLabelSourceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "neohub-labeltest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    // OptionId 'Sel' is a selection (cat 10 / type 4); 'NotSel' is not (no selection type).
    private static OptionId Sel => new() { CategoryId = 10, TypeId = 4 };
    private static OptionId NotSel => new() { CategoryId = 2, TypeId = 5 };

    private static DlsArchiveEntry Entry(ushort typeId, byte versionId, string variant) => new()
    {
        FileName = $"{typeId:X4}_{versionId:X2}{variant}.com.vin",
        FilePath = "x",
        DeviceTypeId = typeId,
        DeviceVersionId = versionId,
        DeviceVariant = variant,
        DeviceType = "Model",
        DeviceVersion = "v1",
        DeviceProtocol = "DLSProNet",
    };

    private string BuildDb()
    {
        var path = Path.Combine(_dir, "labels.db");
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        conn.Open();
        Exec(conn,
            "CREATE TABLE tblOption (fldAOptionID INTEGER PRIMARY KEY, fldACategoryID INT, fldCategoryIndex INT, " +
            "fldATypeID INT, fldTypeIndex INT, fldAType2ID INT, fldType2Index INT, fldPartitionIndex INT, fldOptionSelectionTypeID INT);" +
            "CREATE TABLE tblDevice (fldADeviceID INTEGER PRIMARY KEY, fldDeviceTypeID INT, fldDeviceVersionID INT, fldDeviceVariant TEXT, fldABasePhraseID INT);" +
            "CREATE TABLE tblDeviceOptionSelectionTypeList (fldADeviceID INT, fldOptionSelectionTypeID INT, fldSelectionIndex INT, fldABasePhraseID INT);" +
            "CREATE TABLE tblBasePhrases (fldABasePhraseID INTEGER PRIMARY KEY, fldBasePhrase TEXT);" +
            "CREATE TABLE tblTranslatedPhrases (fldABasePhraseID INT, fldALanguageID INT, fldTranslatedPhrase TEXT);");

        // Options: Sel -> selection type 7; NotSel -> no selection type (NULL).
        Exec(conn,
            "INSERT INTO tblOption (fldAOptionID,fldACategoryID,fldCategoryIndex,fldATypeID,fldTypeIndex,fldAType2ID,fldType2Index,fldPartitionIndex,fldOptionSelectionTypeID) VALUES " +
            "(100, 10,0,4,0,0,0,0, 7), " +
            "(101, 2,0,5,0,0,0,0, NULL);");

        // Devices for type 0x0059. The identity key is (type, version, variant):
        //   dev 10: (89, 2, 'NA')    three choices   -> DeviceNameAlpha
        //   dev 11: (89, 3, 'NA')    two choices     -> DeviceNameBeta   (distinct version, same variant)
        //   dev 12: (89, 2, 'CP-01') no choices      -> DeviceNameGamma  (distinct variant, same version)
        Exec(conn,
            "INSERT INTO tblDevice (fldADeviceID,fldDeviceTypeID,fldDeviceVersionID,fldDeviceVariant,fldABasePhraseID) VALUES " +
            "(10, 89,2,'NA', 600), (11, 89,3,'NA', 601), (12, 89,2,'CP-01', 602);");

        // Choice rows (out of order to prove ORDER BY). dev 10 has 3, dev 11 has 2, dev 12 none.
        Exec(conn,
            "INSERT INTO tblDeviceOptionSelectionTypeList (fldADeviceID,fldOptionSelectionTypeID,fldSelectionIndex,fldABasePhraseID) VALUES " +
            "(10,7,1,501), (10,7,0,500), (10,7,2,502), (11,7,0,500), (11,7,1,501);");
        Exec(conn,
            "INSERT INTO tblBasePhrases (fldABasePhraseID,fldBasePhrase) VALUES " +
            "(500,'ChoiceZeroBase'),(501,'ChoiceOneBase'),(502,'ChoiceTwoBase')," +
            "(600,'DeviceNameAlpha'),(601,'DeviceNameBeta'),(602,'DeviceNameGamma');");
        Exec(conn, "INSERT INTO tblTranslatedPhrases (fldABasePhraseID,fldALanguageID,fldTranslatedPhrase) VALUES (501,9,'ChoiceOneLang9');");
        return path;
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void Create_returns_null_source_when_unconfigured_or_missing()
    {
        Assert.Same(NullDlsLabelSource.Instance, DlsSqliteLabelSource.Create(null, null, NullLogger.Instance));
        Assert.Same(NullDlsLabelSource.Instance,
            DlsSqliteLabelSource.Create(Path.Combine(_dir, "nope.db"), null, NullLogger.Instance));
    }

    [Fact]
    public void Create_returns_null_source_for_a_non_dls_database()
    {
        var path = Path.Combine(_dir, "empty.db");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString()))
        {
            conn.Open();
            Exec(conn, "CREATE TABLE something (x INTEGER);");
        }
        SqliteConnection.ClearAllPools();
        Assert.Same(NullDlsLabelSource.Instance, DlsSqliteLabelSource.Create(path, null, NullLogger.Instance));
    }

    [Fact]
    public async Task Selection_choices_resolve_for_the_exact_device_ordered_by_value()
    {
        var source = DlsSqliteLabelSource.Create(BuildDb(), languageId: null, NullLogger.Instance);
        Assert.True(source.IsAvailable);

        var choices = await source.GetSelectionChoicesAsync(Entry(0x0059, 2, "NA"), Sel);
        Assert.NotNull(choices);
        Assert.Equal(new[] { 0L, 1L, 2L }, choices!.Select(c => c.Value));
        Assert.Equal(new[] { "ChoiceZeroBase", "ChoiceOneBase", "ChoiceTwoBase" }, choices.Select(c => c.Label));
    }

    [Fact]
    public async Task Device_identity_discriminates_version_and_variant()
    {
        var source = DlsSqliteLabelSource.Create(BuildDb(), languageId: null, NullLogger.Instance);

        // Same type+variant, different version -> the v3 row (dev 11), with its own 2-choice set and name.
        Assert.Equal("DeviceNameBeta", await source.GetDeviceLabelAsync(Entry(0x0059, 3, "NA")));
        var v3 = await source.GetSelectionChoicesAsync(Entry(0x0059, 3, "NA"), Sel);
        Assert.Equal(new[] { 0L, 1L }, v3!.Select(c => c.Value));

        // Same type+version, different variant -> the CP-01 row (dev 12): its own name, no choices.
        Assert.Equal("DeviceNameGamma", await source.GetDeviceLabelAsync(Entry(0x0059, 2, "CP-01")));
        Assert.Null(await source.GetSelectionChoicesAsync(Entry(0x0059, 2, "CP-01"), Sel));
    }

    [Fact]
    public async Task Missing_version_falls_back_to_newest_at_or_below()
    {
        // No exact (89,5,'NA') row; the defined fallback is the newest <=5 of that type+variant = v3 (dev 11).
        var source = DlsSqliteLabelSource.Create(BuildDb(), languageId: null, NullLogger.Instance);
        var choices = await source.GetSelectionChoicesAsync(Entry(0x0059, 5, "NA"), Sel);
        Assert.Equal(new[] { 0L, 1L }, choices!.Select(c => c.Value));
        Assert.Equal("DeviceNameBeta", await source.GetDeviceLabelAsync(Entry(0x0059, 5, "NA")));
    }

    [Fact]
    public async Task Selection_choices_prefer_translated_phrase_with_base_fallback()
    {
        var source = DlsSqliteLabelSource.Create(BuildDb(), languageId: 9, NullLogger.Instance);
        var choices = await source.GetSelectionChoicesAsync(Entry(0x0059, 2, "NA"), Sel);
        Assert.NotNull(choices);
        Assert.Equal("ChoiceZeroBase", choices!.Single(c => c.Value == 0).Label);
        Assert.Equal("ChoiceOneLang9", choices.Single(c => c.Value == 1).Label); // has a language-9 translation
        Assert.Equal("ChoiceTwoBase", choices.Single(c => c.Value == 2).Label);  // falls back to base
    }

    [Fact]
    public async Task Non_selection_option_yields_no_choices()
    {
        var source = DlsSqliteLabelSource.Create(BuildDb(), languageId: null, NullLogger.Instance);
        Assert.Null(await source.GetSelectionChoicesAsync(Entry(0x0059, 2, "NA"), NotSel));
    }

    [Fact]
    public async Task Unresolvable_device_yields_no_labels()
    {
        var source = DlsSqliteLabelSource.Create(BuildDb(), languageId: null, NullLogger.Instance);
        Assert.Null(await source.GetSelectionChoicesAsync(Entry(0x0099, 2, "NA"), Sel)); // unknown device type
        Assert.Null(await source.GetDeviceLabelAsync(Entry(0x0099, 2, "NA")));
    }
}
