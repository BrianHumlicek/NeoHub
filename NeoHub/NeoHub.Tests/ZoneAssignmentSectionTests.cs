using DSC.TLink.ITv2.Messages;
using NeoHub.Services.PanelConfiguration;
using NeoHub.Services.PanelConfiguration.Sections;
using Xunit;

namespace NeoHub.Tests;

/// <summary>
/// Issue #56: zone assignment bitmaps in sections [201]+ are LSB-first.
/// Bit 0 (0x01) of subsection 001 is zone 1, bit 7 (0x80) is zone 8,
/// bit 0 of subsection 002 is zone 9, and so on.
/// </summary>
public class ZoneAssignmentSectionTests
{
    private static readonly PanelCapabilities Capabilities = new()
    {
        MaxZones = 16,
        MaxPartitions = 2,
        MaxUsers = 0,
        MaxFOBs = 0,
        MaxProxTags = 0,
        MaxOutputs = 0,
    };

    [Fact]
    public void Decodes_the_maintainers_DLS_observation()
    {
        // Confirmed on a real panel with the OEM DLS software: starting with zones 1 to 16
        // assigned (FF FF), unassigning zone 8 clears bit 7 of byte 1, and unassigning zone 9
        // clears bit 0 of byte 2. Before the fix NeoHub showed zones 1 and 16 as unassigned.
        var section = new ZoneAssignmentSection(Capabilities);

        section.ImportItem(1, [0x7F, 0xFE]);

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 10, 11, 12, 13, 14, 15, 16 }, AssignedZones(section, 1));
    }

    [Theory]
    [InlineData(0x01, 0x00, 1)]
    [InlineData(0x02, 0x00, 2)]
    [InlineData(0x80, 0x00, 8)]
    [InlineData(0x00, 0x01, 9)]
    [InlineData(0x00, 0x80, 16)]
    public void Decodes_a_single_bit_as_the_expected_zone(byte byte1, byte byte2, int expectedZone)
    {
        var section = new ZoneAssignmentSection(Capabilities);

        section.ImportItem(1, [byte1, byte2]);

        Assert.Equal(new[] { expectedZone }, AssignedZones(section, 1));
    }

    [Fact]
    public async Task ReadAllAsync_requests_one_subsection_per_8_zones_and_decodes_LSB_first()
    {
        // ReadAllAsync is the path the app uses (PanelConfigurationService.ReadAllAsync).
        var section = new ZoneAssignmentSection(Capabilities);
        var panel = new Dictionary<(ushort Section, ushort Sub), byte>
        {
            [(201, 1)] = 0x7F, [(201, 2)] = 0xFE,   // partition 1: all but zones 8 and 9
            [(202, 1)] = 0x01, [(202, 2)] = 0x80,   // partition 2: zones 1 and 16
        };
        var requested = new List<ushort[]>();

        await section.ReadAllAsync((request, _) =>
        {
            requested.Add(request.SectionAddress);
            return Task.FromResult<SectionReadResponse?>(new SectionReadResponse
            {
                SectionAddress = request.SectionAddress,
                SectionData = [panel[(request.SectionAddress[0], request.SectionAddress[1])]],
            });
        }, CancellationToken.None);

        Assert.Equal(
            new[] { new ushort[] { 201, 1 }, new ushort[] { 201, 2 }, new ushort[] { 202, 1 }, new ushort[] { 202, 2 } },
            requested);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 10, 11, 12, 13, 14, 15, 16 }, AssignedZones(section, 1));
        Assert.Equal(new[] { 1, 16 }, AssignedZones(section, 2));
    }

    [Fact]
    public async Task WriteAsync_sends_LSB_first_bitmaps_to_the_panel()
    {
        // Partition 2 so the test also covers the section address ([202] for partition 2).
        var section = new ZoneAssignmentSection(Capabilities);
        section.Import(new byte[4]);
        var writes = new List<(ushort[] Address, byte[] Data)>();
        var zones = new bool[16];
        zones[0] = true;   // zone 1  -> byte 1 bit 0
        zones[8] = true;   // zone 9  -> byte 2 bit 0
        zones[15] = true;  // zone 16 -> byte 2 bit 7

        var result = await section.WriteAsync((request, _) =>
        {
            writes.Add((request.SectionAddress, request.SectionData));
            return Task.FromResult(new SectionResult(true));
        }, partition: 2, zones, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(2, writes.Count);
        Assert.Equal(new ushort[] { 202, 1 }, writes[0].Address);
        Assert.Equal(new byte[] { 0x01 }, writes[0].Data);
        Assert.Equal(new ushort[] { 202, 2 }, writes[1].Address);
        Assert.Equal(new byte[] { 0x81 }, writes[1].Data);
        Assert.Equal(new[] { 1, 9, 16 }, AssignedZones(section, 2));
    }

    [Fact]
    public void ExportItem_encodes_LSB_first()
    {
        var section = new ZoneAssignmentSection(Capabilities);
        section.ImportItem(1, [0x00, 0x00]);
        section.Values[0, 0] = true;   // zone 1
        section.Values[0, 8] = true;   // zone 9
        section.Values[0, 15] = true;  // zone 16

        Assert.Equal(new byte[] { 0x01, 0x81 }, section.ExportItem(1));
    }

    [Fact]
    public void Every_byte_value_round_trips_unchanged()
    {
        // Saved config files store raw panel bytes from Export(), so import then export
        // must never change them. This also held before the fix (both directions were reversed),
        // which is why files saved by older versions still load correctly.
        var section = new ZoneAssignmentSection(Capabilities);
        for (int value = 0; value <= 0xFF; value++)
        {
            byte[] raw = [(byte)value, (byte)(0xFF - value)];
            section.ImportItem(1, raw);
            Assert.Equal(raw, section.ExportItem(1));
        }
    }

    [Fact]
    public async Task ReadAsync_works_on_a_fresh_section()
    {
        // Single-partition read without a prior ReadAllAsync or Import. Used to throw
        // IndexOutOfRangeException because the assignment table started out 0 x 0.
        var section = new ZoneAssignmentSection(Capabilities);
        var panel = new Dictionary<ushort, byte> { [1] = 0x01, [2] = 0x80 };
        var requested = new List<ushort[]>();

        await section.ReadAsync((request, _) =>
        {
            requested.Add(request.SectionAddress);
            return Task.FromResult<SectionReadResponse?>(new SectionReadResponse
            {
                SectionAddress = request.SectionAddress,
                SectionData = [panel[request.SectionAddress[1]]],
            });
        }, partition: 2, CancellationToken.None);

        Assert.Equal(new[] { new ushort[] { 202, 1 }, new ushort[] { 202, 2 } }, requested);
        Assert.Equal(new[] { 1, 16 }, AssignedZones(section, 2));
        Assert.Empty(AssignedZones(section, 1));
    }

    [Fact]
    public async Task A_fresh_section_behaves_as_nothing_assigned()
    {
        var section = new ZoneAssignmentSection(Capabilities);
        var writes = new List<byte[]>();

        Assert.Empty(section.Items);
        Assert.Equal(new byte[] { 0x00, 0x00 }, section.ExportItem(1));
        Assert.Equal(new byte[4], section.Export());
        Assert.EndsWith("(none)", section.FormatItemValue(1));
        var result = await section.WriteItemAsync((request, _) =>
        {
            writes.Add(request.SectionData);
            return Task.FromResult(new SectionResult(true));
        }, item: 1, CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal(new[] { new byte[] { 0x00 }, new byte[] { 0x00 } }, writes);
    }

    private static int[] AssignedZones(ZoneAssignmentSection section, int partition) =>
        section.Items.SingleOrDefault(i => i.Partition == partition).Zones ?? [];
}
