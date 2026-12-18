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

using DSC.TLink.Extensions;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// The library's top edge for DLSProNet: reading and writing raw byte ranges at
/// panel addresses. This is pure wire mechanics — how to phrase a read or a write
/// of an in-page address range — and is deliberately catalog-agnostic. It does not
/// know which option lives at which address or how to decode the bytes; the command
/// codes, the page-bank address, and the address/length all come from the caller
/// (the service layer, driven by the device's option-ID/address catalog).
///
/// Addresses here are the 16-bit in-page address (the low word of the panel's 32-bit
/// address). The high word selects a page/bank, chosen with <see cref="SelectPageAsync"/>
/// before reads or writes on that page.
///
/// Re-expresses the DLS client's ReadInstruction / WriteInstruction wire layout:
///   read  request data = [addrHi][addrLo][count]              (reply command = dataResponseCommand)
///   write request data = [addrHi][addrLo][data...]            (reply command = ACK)
/// </summary>
/// <remarks>
/// This is the <b>plain linear-address</b> variant (DSC ReadInstruction / WriteInstruction /
/// FixedLengthReadInstruction). The DLS client also has a <b>section-number-ID</b> variant
/// (ReadSectionNumberIDsInstruction and friends, addressed by section number rather than a
/// linear address — see <see cref="SectionNumberIdRange"/>) and a sequence-numbered
/// <b>networked OptionID</b> variant (command 0x81, CRC-16). Captured TL/DLSProNet panel
/// traffic uses the section-number-ID path, so this type is a building block for the
/// linear-address panels, not the wire shape for a section-number panel. Which path a device
/// uses is a catalog fact (OptionIDSectionNumberMap present => section-number-ID).
/// </remarks>
internal sealed class DLSProNetReadWrite
{
    private readonly IDLSProNetSession _session;

    public DLSProNetReadWrite(IDLSProNetSession session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>
    /// Read <paramref name="count"/> bytes starting at the in-page <paramref name="address"/>.
    /// <paramref name="uploadCommand"/> is the command-set's read ("upload") command and
    /// <paramref name="dataResponseCommand"/> the data-response the panel answers with — both
    /// supplied from the catalog. Assumes a plain data response (no echoed address prefix),
    /// which holds for the standard data-response command.
    /// </summary>
    public async Task<Result<byte[]>> ReadAsync(
        ushort uploadCommand,
        ushort dataResponseCommand,
        ushort address,
        byte count,
        CancellationToken ct = default)
    {
        var requestData = new byte[] { address.HighByte(), address.LowByte(), count };
        var response = await _session.SendCommandAsync(new DLSProNetInstruction(uploadCommand, requestData), ct);
        if (response.IsFailure)
            return Result<byte[]>.Fail(response.Error!.Value);

        var instruction = response.Value;
        if (instruction.Command != dataResponseCommand)
            return Result<byte[]>.Fail(
                TLinkErrorCode.PacketParseError,
                $"Expected data response 0x{dataResponseCommand:X4}, got 0x{instruction.Command:X4}");

        if (instruction.Data.Length != count)
            return Result<byte[]>.Fail(
                TLinkErrorCode.PacketParseError,
                $"Expected {count} data bytes, got {instruction.Data.Length}");

        return Result<byte[]>.Ok(instruction.Data.ToArray());
    }

    /// <summary>
    /// Write <paramref name="data"/> starting at the in-page <paramref name="address"/> using
    /// the command-set's write ("download") command. Succeeds only when the panel ACKs.
    /// </summary>
    public async Task<Result> WriteAsync(
        ushort downloadCommand,
        ushort address,
        ReadOnlyMemory<byte> data,
        CancellationToken ct = default)
    {
        var requestData = new byte[2 + data.Length];
        requestData[0] = address.HighByte();
        requestData[1] = address.LowByte();
        data.Span.CopyTo(requestData.AsSpan(2));

        var response = await _session.SendCommandAsync(new DLSProNetInstruction(downloadCommand, requestData), ct);
        if (response.IsFailure)
            return Result.Fail(response.Error!.Value);

        if (response.Value.Command != (ushort)DLSProNetCommand.ACK)
            return Result.Fail(
                TLinkErrorCode.PacketParseError,
                $"Expected ACK, got 0x{response.Value.Command:X4}");

        return Result.Ok();
    }

    /// <summary>
    /// Select the page/bank (the high word of a 32-bit address) by writing its low byte to
    /// the command-set's page-bank address, before reads or writes on that page.
    /// </summary>
    public Task<Result> SelectPageAsync(
        ushort downloadCommand,
        ushort pageBankAddress,
        byte page,
        CancellationToken ct = default)
        => WriteAsync(downloadCommand, pageBankAddress, new byte[] { page }, ct);
}
