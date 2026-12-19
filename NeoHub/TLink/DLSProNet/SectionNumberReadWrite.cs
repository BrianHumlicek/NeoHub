// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

namespace DSC.TLink.DLSProNet;

/// <summary>
/// One section to read: the section-number range plus how many response bytes it
/// returns. For this layer each item must name exactly one section ID
/// (<see cref="SectionNumberIdRange.SectionNumberCount"/> == 1).
/// </summary>
public sealed record SectionNumberReadItem
{
    public required SectionNumberIdRange Range { get; init; }

    /// <summary>Number of response bytes this section returns (from the device catalog).</summary>
    public required int Length { get; init; }
}

/// <summary>
/// One section to write: the section-number range and its value bytes, with an optional
/// per-byte bit mask. When <see cref="Mask"/> is set the range's MaskIsUsed flag is raised
/// and the value is emitted as interleaved mask/value byte pairs; <see cref="Mask"/> must
/// then be the same length as <see cref="Value"/>. Each item must name exactly one section ID.
/// </summary>
public sealed record SectionNumberWriteItem
{
    public required SectionNumberIdRange Range { get; init; }
    public required ReadOnlyMemory<byte> Value { get; init; }
    public ReadOnlyMemory<byte>? Mask { get; init; }
}

/// <summary>
/// The DLSProNet section-number-ID read/write instruction layer: the wire operations a
/// section-number panel uses to upload and download option data (DSC
/// ReadSectionNumberIDsInstruction / WriteSectionNumberIDsInstruction). It phrases a request
/// as a <see cref="SectionNumberIdRangeCollection"/> carried by <see cref="DLSProNetInstruction"/>
/// under catalog-supplied command codes, and splits the response by each section's length.
/// It is catalog-agnostic: which option maps to which section number(s) and length comes from
/// the device's OptionIDSectionNumberMap, supplied by the service layer.
/// </summary>
/// <remarks>
/// This layer handles single-section-ID ranges (SectionNumberCount == 1), the unit the catalog
/// yields per option. Coalescing consecutive IDs into multi-ID ranges (a wire-size optimization
/// the panel also accepts as separate ranges) is not done here.
/// </remarks>
internal sealed class SectionNumberReadWrite
{
    private const byte MaskIsUsed = (byte)SectionNumberIdRangeFlags.MaskIsUsed;

    private readonly IDLSProNetSession _session;
    private readonly DlsOptionTransport _transport;

    public SectionNumberReadWrite(
        IDLSProNetSession session, DlsOptionTransport transport = DlsOptionTransport.PanelTunnel)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _transport = transport;
    }

    // Route the instruction by store: a communicator's own options go out as a direct frame, panel
    // options are relayed through the 0x0007 tunnel. The two share the same request/response grammar;
    // only the transport framing differs.
    private Task<Result<DLSProNetInstruction>> SendAsync(DLSProNetInstruction request, CancellationToken ct) =>
        _transport == DlsOptionTransport.CommunicatorDirect
            ? _session.SendDirectCommandAsync(request, ct)
            : _session.SendCommandAsync(request, ct);

    /// <summary>
    /// Read the given sections. <paramref name="uploadCommand"/> and
    /// <paramref name="dataResponseCommand"/> are the device catalog's section-number read and
    /// data-response command codes. On success returns one byte array per item, in request
    /// order, each of that item's <see cref="SectionNumberReadItem.Length"/>.
    /// </summary>
    public async Task<Result<IReadOnlyList<byte[]>>> ReadAsync(
        ushort uploadCommand,
        ushort dataResponseCommand,
        IReadOnlyList<SectionNumberReadItem> items,
        CancellationToken ct = default)
    {
        if (items is null || items.Count == 0)
            throw new ArgumentException("At least one section is required.", nameof(items));

        var ranges = new SectionNumberIdRange[items.Count];
        int expectedTotal = 0;
        for (int i = 0; i < items.Count; i++)
        {
            RequireSingleSection(items[i].Range, nameof(items));
            if (items[i].Length < 0)
                throw new ArgumentException("Section length cannot be negative.", nameof(items));
            ranges[i] = items[i].Range;
            expectedTotal += items[i].Length;
        }

        var collection = new SectionNumberIdRangeCollection(ranges);
        var response = await SendAsync(
            new DLSProNetInstruction(uploadCommand, collection.GetByteValue()), ct);
        if (response.IsFailure)
            return Result<IReadOnlyList<byte[]>>.Fail(response.Error!.Value);

        var instruction = response.Value;
        if (instruction.Command != dataResponseCommand)
            return Result<IReadOnlyList<byte[]>>.Fail(
                TLinkErrorCode.PacketParseError,
                $"Expected data response 0x{dataResponseCommand:X4}, got 0x{instruction.Command:X4}");

        if (instruction.Data.Length != expectedTotal)
            return Result<IReadOnlyList<byte[]>>.Fail(
                TLinkErrorCode.PacketParseError,
                $"Expected {expectedTotal} data bytes, got {instruction.Data.Length}");

        var result = new byte[items.Count][];
        int offset = 0;
        for (int i = 0; i < items.Count; i++)
        {
            result[i] = instruction.Data.Slice(offset, items[i].Length).ToArray();
            offset += items[i].Length;
        }

        return Result<IReadOnlyList<byte[]>>.Ok(result);
    }

    /// <summary>
    /// Write the given sections using the catalog's section-number write ("download") command.
    /// Each item contributes its range descriptor followed by its value bytes; when an item has
    /// a mask, the range's MaskIsUsed flag is set and the bytes are emitted as interleaved
    /// mask/value pairs. Succeeds only when the panel ACKs.
    /// </summary>
    public async Task<Result> WriteAsync(
        ushort downloadCommand,
        IReadOnlyList<SectionNumberWriteItem> items,
        CancellationToken ct = default)
    {
        if (items is null || items.Count == 0)
            throw new ArgumentException("At least one section is required.", nameof(items));

        byte[] payload = BuildWriteBuffer(items);

        var response = await SendAsync(
            new DLSProNetInstruction(downloadCommand, payload), ct);
        if (response.IsFailure)
            return Result.Fail(response.Error!.Value);

        if (response.Value.Command != (ushort)DLSProNetCommand.ACK)
            return Result.Fail(
                TLinkErrorCode.PacketParseError,
                $"Expected ACK, got 0x{response.Value.Command:X4}");

        return Result.Ok();
    }

    /// <summary>Build the write request payload (sync so it can use spans).</summary>
    private static byte[] BuildWriteBuffer(IReadOnlyList<SectionNumberWriteItem> items)
    {
        var buffer = new List<byte>();
        foreach (var item in items)
        {
            RequireSingleSection(item.Range, nameof(items));
            var value = item.Value.Span;

            byte[] rangeBytes = item.Range.GetByteValue();
            if (item.Mask.HasValue)
            {
                if (item.Mask.Value.Length != value.Length)
                    throw new ArgumentException(
                        $"Mask length {item.Mask.Value.Length} must equal value length {value.Length}.", nameof(items));
                rangeBytes[0] |= MaskIsUsed;
            }

            buffer.AddRange(rangeBytes);

            if (item.Mask.HasValue)
            {
                var mask = item.Mask.Value.Span;
                for (int i = 0; i < value.Length; i++)
                {
                    buffer.Add(mask[i]);
                    buffer.Add(value[i]);
                }
            }
            else
            {
                for (int i = 0; i < value.Length; i++)
                    buffer.Add(value[i]);
            }
        }

        return buffer.ToArray();
    }

    private static void RequireSingleSection(SectionNumberIdRange range, string paramName)
    {
        if (range is null)
            throw new ArgumentException("Range cannot be null.", paramName);
        if (range.SectionNumberCount != 1)
            throw new ArgumentException(
                "This layer handles single-section-ID ranges (SectionNumberCount == 1).", paramName);
    }
}
