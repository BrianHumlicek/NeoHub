using DSC.TLink.ITv2.Messages;
using NeoHub.Services.PanelConfiguration;
using NeoHub.Services.PanelConfiguration.Sections;
using Xunit;

namespace NeoHub.Tests;

/// <summary>
/// Issue #63: section [200] holds one bitmask byte at [200][001]: bit 0 = partition 1 ... bit 7 =
/// partition 8 (DSC Neo reference manual, "[200] Partition Mask", "001 - Partition 1 to 8 Enable
/// Mask"). It is not one byte per partition. These tests pin the read to [200][001] with no count,
/// the bit decoding, and a read-modify-write that touches only the target partition's bit.
/// </summary>
public class PartitionEnableSectionTests
{
    private static readonly PanelCapabilities Capabilities = new()
    {
        MaxZones = 32,
        MaxPartitions = 4,
        MaxUsers = 0,
        MaxFOBs = 0,
        MaxProxTags = 0,
        MaxOutputs = 0,
    };

    private static SendSectionRead Panel(byte mask, List<SectionRead> requests) => (request, _) =>
    {
        requests.Add(request);
        return Task.FromResult<SectionReadResponse?>(new SectionReadResponse
        {
            SectionAddress = request.SectionAddress,
            SectionData = [mask],
        });
    };

    [Fact]
    public async Task ReadAllAsync_reads_only_200_001_without_a_count()
    {
        var section = new PartitionEnableSection(Capabilities);
        var requests = new List<SectionRead>();

        await section.ReadAllAsync(Panel(0x03, requests), CancellationToken.None);

        var request = Assert.Single(requests);
        Assert.Equal(new ushort[] { 200, 1 }, request.SectionAddress);
        Assert.Equal(1, request.Count); // default: no Count byte on the wire
    }

    [Theory]
    [InlineData(0x01, new[] { PartitionEnable.Enabled, PartitionEnable.Disabled, PartitionEnable.Disabled, PartitionEnable.Disabled })]
    [InlineData(0x03, new[] { PartitionEnable.Enabled, PartitionEnable.Enabled, PartitionEnable.Disabled, PartitionEnable.Disabled })]
    [InlineData(0x09, new[] { PartitionEnable.Enabled, PartitionEnable.Disabled, PartitionEnable.Disabled, PartitionEnable.Enabled })]
    public async Task Decodes_the_mask_one_bit_per_partition(byte mask, PartitionEnable[] expected)
    {
        var section = new PartitionEnableSection(Capabilities);

        await section.ReadAllAsync(Panel(mask, []), CancellationToken.None);

        Assert.Equal(expected, section.Values);
    }

    [Fact]
    public async Task WriteAsync_changes_only_that_partitions_bit_in_200_001()
    {
        var section = new PartitionEnableSection(Capabilities);
        await section.ReadAllAsync(Panel(0x03, []), CancellationToken.None);
        var writes = new List<SectionWrite>();
        SendSectionWrite send = (request, _) =>
        {
            writes.Add(request);
            return Task.FromResult(new SectionResult(true));
        };

        await section.WriteAsync(send, 2, PartitionEnable.Disabled, CancellationToken.None);
        await section.WriteAsync(send, 4, PartitionEnable.Enabled, CancellationToken.None);

        Assert.Equal(2, writes.Count);
        Assert.All(writes, w => Assert.Equal(new ushort[] { 200, 1 }, w.SectionAddress));
        Assert.Equal(new byte[] { 0x01 }, writes[0].SectionData);
        Assert.Equal(new byte[] { 0x09 }, writes[1].SectionData);
        Assert.Equal(PartitionEnable.Disabled, section[2]);
        Assert.Equal(PartitionEnable.Enabled, section[4]);
    }

    [Fact]
    public async Task WriteAsync_refuses_before_the_mask_has_been_read()
    {
        var section = new PartitionEnableSection(Capabilities);
        var writes = 0;

        var result = await section.WriteAsync((_, _) => { writes++; return Task.FromResult(new SectionResult(true)); },
            2, PartitionEnable.Enabled, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(0, writes);
    }
}
