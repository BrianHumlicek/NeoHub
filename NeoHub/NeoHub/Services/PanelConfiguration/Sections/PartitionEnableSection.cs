using DSC.TLink.ITv2.Messages;

namespace NeoHub.Services.PanelConfiguration.Sections;

/// <summary>
/// Partition enable/disable from installer programming section [200].
/// Address: [200][001] — one bitmask byte for all partitions
/// (bit 0 = partition 1 ... bit 7 = partition 8), not one byte per partition.
/// Values are kept one per partition so callers and saved files are unchanged.
/// </summary>
public class PartitionEnableSection(PanelCapabilities capabilities)
    : SectionGroup<PartitionEnable>(capabilities)
{
    private static readonly ushort[] MaskAddress = [200, 1];

    /// <summary>The mask byte as last read from (or written to) the panel; null until read.</summary>
    private byte? _mask;

    public override string DisplayName => "Partition Enable";
    public override int MaxItems => Capabilities.MaxPartitions;

    // Every partition lives in the same byte.
    protected override ushort[] GetItemAddress(int item) => MaskAddress;

    /// <summary>Reads the single [200][001] mask byte (no Count: a bulk read runs on into [201]...).</summary>
    public override async Task ReadAllAsync(SendSectionRead send, CancellationToken ct)
    {
        var response = await send(new SectionRead { SectionAddress = MaskAddress }, ct);
        if (response?.SectionData is { Length: > 0 } data)
        {
            _mask = data[0];
            Import(FromMask(data[0]));
        }
        else
        {
            Import([]);
        }
    }

    public override Task ReadAsync(SendSectionRead send, int item, CancellationToken ct)
        => ReadAllAsync(send, ct);

    /// <summary>
    /// Read-modify-write of the mask: only this partition's bit changes, so bits for
    /// partitions NeoHub does not track are kept as the panel had them.
    /// </summary>
    public override async Task<SectionResult> WriteAsync(
        SendSectionWrite send, int item, PartitionEnable value, CancellationToken ct)
    {
        if (_mask is not byte mask || item < 1 || item > Math.Min(MaxItems, 8))
            return new SectionResult(false, "Read Partition Enable [200] from the panel before changing it");

        byte bit = (byte)(1 << (item - 1));
        byte newMask = value == PartitionEnable.Enabled ? (byte)(mask | bit) : (byte)(mask & ~bit);

        var result = await send(
            new SectionWrite { SectionAddress = MaskAddress, SectionData = [newMask] }, ct);

        if (result.Success)
        {
            _mask = newMask;
            Import(FromMask(newMask));
        }

        return result;
    }

    private byte[] FromMask(byte mask)
    {
        var bytes = new byte[MaxItems];
        for (int i = 0; i < bytes.Length && i < 8; i++)
            bytes[i] = (byte)((mask >> i) & 1);
        return bytes;
    }

    // File export/import keep one byte per partition (0 = disabled, 1 = enabled).
    protected override PartitionEnable[] DeserializeAll(byte[] data, int count)
    {
        var result = new PartitionEnable[count];
        for (int i = 0; i < Math.Min(data.Length, count); i++)
            result[i] = data[i] != 0 ? PartitionEnable.Enabled : PartitionEnable.Disabled;
        return result;
    }

    protected override byte[] SerializeAll(PartitionEnable[] values)
        => values.Select(v => (byte)v).ToArray();

    public override string FormatItemValue(int item)
    {
        var value = this[item];
        return _mask is byte mask
            ? $"{value} (bit {item} of mask {mask:X2})"
            : value.ToString();
    }
}

public enum PartitionEnable : byte
{
    Disabled = 0,
    Enabled = 1,
}
