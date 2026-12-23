using System.Text;
using DSC.TLink.DLSProNet;
using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Services.DLSProNet;
using Xunit;

namespace NeoHub.Tests;

/// <summary>
/// The DLS device-archive index: pure device-to-archive resolution (type match with a
/// version tie-break), indexing a folder of synthetic <c>.com.vin</c> headers, and loading
/// the referenced <c>.sec.bin</c> map. Synthetic archive data only; no DSC catalog content.
/// </summary>
public class DlsArchiveIndexTests
{
    private static DlsArchiveEntry Entry(ushort typeId, byte verId, string name, string? secMap = "m.sec.bin") =>
        new()
        {
            FileName = name,
            FilePath = name,
            DeviceTypeId = typeId,
            DeviceVersionId = verId,
            DeviceVariant = "",
            DeviceType = "t",
            DeviceVersion = "v",
            DeviceProtocol = "TLSectionNumberID",
            SectionNumberMapName = secMap,
        };

    [Fact]
    public void FindCandidates_returns_only_matching_device_type()
    {
        var entries = new[] { Entry(0x0059, 0x01, "a"), Entry(0x0059, 0x13, "b"), Entry(0x001E, 0x00, "c") };

        var found = DlsArchiveIndex.FindCandidates(entries, 0x0059);

        Assert.Equal(2, found.Count);
        Assert.DoesNotContain(found, e => e.DeviceTypeId == 0x001E);
    }

    [Fact]
    public void ResolveBest_returns_the_single_type_match()
    {
        var entries = new[] { Entry(0x0059, 0x13, "a"), Entry(0x001E, 0x00, "b") };

        var best = DlsArchiveIndex.ResolveBest(entries, 0x0059, softwareVersion: 0x99);

        Assert.NotNull(best);
        Assert.Equal("a", best!.Entry.FileName);
    }

    [Fact]
    public void ResolveBest_breaks_a_tie_on_software_version()
    {
        var entries = new[] { Entry(0x0059, 0x01, "a"), Entry(0x0059, 0x13, "b") };

        var best = DlsArchiveIndex.ResolveBest(entries, 0x0059, softwareVersion: 0x13);

        Assert.NotNull(best);
        Assert.Equal("b", best!.Entry.FileName);
    }

    [Fact]
    public void ResolveBest_collapses_variants_that_share_a_section_map()
    {
        // Same type+version, different market/approval variants, one shared .sec.bin.
        var entries = new[]
        {
            Entry(0x0059, 0x13, "ADC", "SCW_v1.16.sec.bin"),
            Entry(0x0059, 0x13, "CP-01", "SCW_v1.16.sec.bin"),
            Entry(0x0059, 0x10, "NA", "SCW_v1.0.sec.bin"),
        };

        var best = DlsArchiveIndex.ResolveBest(entries, 0x0059, softwareVersion: 0x13);

        Assert.NotNull(best);
        Assert.Equal("SCW_v1.16.sec.bin", best!.Entry.SectionNumberMapName);
    }

    [Theory]
    [InlineData(0x99, "b")]   // newer than any archive: the newest
    [InlineData(0x15, "a")]   // between two: the newest older one
    [InlineData(0x05, "a")]   // older than any: the oldest
    public void ResolveBest_uses_the_nearest_version_and_says_it_is_inexact(byte reported, string expected)
    {
        var entries = new[] { Entry(0x0059, 0x10, "a", "mapA.sec.bin"), Entry(0x0059, 0x20, "b", "mapB.sec.bin") };

        var best = DlsArchiveIndex.ResolveBest(entries, 0x0059, reported);

        Assert.Equal(expected, best!.Entry.FileName);
        Assert.False(best.ExactVersion);
    }

    [Theory]
    [InlineData(2, "CP-01")]
    [InlineData(1, "STND")]
    public void ResolveBest_picks_the_variant_from_the_approval(byte approval, string expected)
    {
        var entries = new[] { "ADC", "CP-01", "STND" }
            .Select(v => Entry(0x0120, 0x13, v) with { DeviceVariant = v }).ToList();

        var best = DlsArchiveIndex.ResolveBest(entries, 0x0120, 0x13, approval);

        Assert.Equal(expected, best!.Entry.DeviceVariant);
        Assert.True(best.ExactVersion);
    }

    [Fact]
    public void ResolveBest_is_null_when_no_type_matches()
    {
        var entries = new[] { Entry(0x0059, 0x13, "a") };

        Assert.Null(DlsArchiveIndex.ResolveBest(entries, 0x9999, softwareVersion: 0x00));
    }

    [Fact]
    public void Index_reads_com_vin_headers_from_the_directory()
    {
        var dir = TempDir();
        WriteComVin(dir, "0059_13NA.com.vin", 0x0059, 0x13, "NA", "TLSectionNumberID", "SCWtest_v1.sec.bin");
        WriteComVin(dir, "001E_00.com.vin", 0x001E, 0x00, "", "TL", "PCtest.sec.bin");

        var index = new DlsArchiveIndex(dir, NullLogger<DlsArchiveIndex>.Instance);

        Assert.Equal(2, index.Entries.Count);
        var neo = index.FindCandidates(0x0059);
        Assert.Single(neo);
        Assert.Equal((byte)0x13, neo[0].DeviceVersionId);
        Assert.Equal("NA", neo[0].DeviceVariant);
        Assert.Equal("SCWtest_v1.sec.bin", neo[0].SectionNumberMapName);
    }

    [Fact]
    public async Task LoadSectionMap_reads_and_parses_the_referenced_file()
    {
        var dir = TempDir();
        WriteComVin(dir, "0059_13NA.com.vin", 0x0059, 0x13, "NA", "TLSectionNumberID", "SCWtest_v1.sec.bin");
        File.WriteAllBytes(Path.Combine(dir, "SCWtest_v1.sec.bin"), MinimalSectionMapBlob());

        var index = new DlsArchiveIndex(dir, NullLogger<DlsArchiveIndex>.Instance);
        var entry = index.FindCandidates(0x0059).Single();

        var map = await index.LoadSectionMapAsync(entry);

        Assert.NotNull(map);
        Assert.Empty(map!.Options);
    }

    [Fact]
    public async Task LoadSectionMap_is_null_when_the_file_is_missing()
    {
        var dir = TempDir();
        WriteComVin(dir, "0059_13NA.com.vin", 0x0059, 0x13, "NA", "TLSectionNumberID", "absent.sec.bin");

        var index = new DlsArchiveIndex(dir, NullLogger<DlsArchiveIndex>.Instance);
        var entry = index.FindCandidates(0x0059).Single();

        Assert.Null(await index.LoadSectionMapAsync(entry));
    }

    // --- synthetic FastSerializer blob helpers -------------------------------------------

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neohub-archive-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteComVin(
        string dir, string fileName, ushort typeId, byte verId, string variant, string protocol, string secMap)
    {
        var b = new BlobBuilder();
        b.U16(17);                                   // version (>= 6: variant + optional cloaked block)
        b.ByteArray(Encoding.ASCII.GetBytes("1.0"));
        b.Str(variant);
        b.Bool(false);                               // no cloaked option-ID ranges
        b.Str("DeviceType");
        b.Str("DeviceVersion");
        b.U16(typeId);
        b.Byte(verId);
        b.Str(protocol);
        b.U32(512);
        b.U32(512);
        b.DeviceDelays();
        b.Dictionary(
            ("OptionIDSectionNumberMapName", secMap),
            ("SectionsFile", "Test.Sections.bin"));
        File.WriteAllBytes(Path.Combine(dir, fileName), b.Build());
    }

    // A valid option-map blob with version 6 (no command words in the stream) and no options.
    private static byte[] MinimalSectionMapBlob()
    {
        var b = new BlobBuilder();
        b.U16(6);
        b.ByteArray(Encoding.ASCII.GetBytes("1.0"));
        b.OptInt(0);                                 // zero option maps
        b.OptInt(0);                                 // zero transforms
        b.OptInt(0);                                 // zero transform assignments
        b.Byte(BlobBuilder.EmptyStringTag);          // no section-number prefix
        return b.Build();
    }

    private sealed class BlobBuilder
    {
        // SerializedType tag values (enum is internal to TLink; NullType = 128, sequential).
        public const byte EmptyStringTag = 185;
        private const byte ByteArrayTag = 212;
        private const byte StringArrayTag = 227;

        private readonly List<byte> _main = new();
        private readonly List<string> _tokens = new();

        public void U16(ushort v) => _main.AddRange(BitConverter.GetBytes(v));
        public void U32(uint v) => _main.AddRange(BitConverter.GetBytes(v));
        public void Byte(byte v) => _main.Add(v);
        public void Bool(bool v) => _main.Add(v ? (byte)1 : (byte)0);
        public void OptInt(int v) => Varint(_main, v);
        public void DeviceDelays() { Byte(9); U16(1); U16(2); U16(3); U16(4); Byte(0); }

        public void ByteArray(byte[] bytes)
        {
            _main.Add(ByteArrayTag);
            Varint(_main, bytes.Length);
            _main.AddRange(bytes);
        }

        public void Str(string s)
        {
            if (s.Length == 0) { _main.Add(EmptyStringTag); return; }
            int idx = TokenIndex(s);
            _main.Add((byte)(idx & 0x7F));
            Varint(_main, idx >> 7);
        }

        public void Dictionary(params (string Key, string Value)[] entries)
        {
            StrArray(entries.Select(e => e.Key));
            StrArray(entries.Select(e => e.Value));
        }

        private void StrArray(IEnumerable<string> items)
        {
            var list = items.ToList();
            _main.Add(StringArrayTag);
            Varint(_main, list.Count);
            foreach (var s in list) Str(s);
        }

        private int TokenIndex(string s)
        {
            int i = _tokens.IndexOf(s);
            if (i < 0) { _tokens.Add(s); i = _tokens.Count - 1; }
            return i;
        }

        public byte[] Build()
        {
            var tokens = new List<byte>();
            Varint(tokens, _tokens.Count);
            foreach (var t in _tokens)
            {
                var utf8 = Encoding.UTF8.GetBytes(t);
                Varint(tokens, utf8.Length);
                tokens.AddRange(utf8);
            }
            Varint(tokens, 0); // no object tokens

            var blob = new List<byte>();
            blob.AddRange(BitConverter.GetBytes(4 + _main.Count));
            blob.AddRange(_main);
            blob.AddRange(tokens);
            return blob.ToArray();
        }

        private static void Varint(List<byte> buf, long value)
        {
            ulong v = (ulong)value;
            do
            {
                byte x = (byte)(v & 0x7F);
                v >>= 7;
                if (v != 0) x |= 0x80;
                buf.Add(x);
            }
            while (v != 0);
        }
    }
}
