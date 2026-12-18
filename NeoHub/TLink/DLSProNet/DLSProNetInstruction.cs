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
/// The DLSProNet instruction envelope (L3), carried as the TLink frame payload. It is the
/// logical unit — a command and its data; the per-session <em>sequence number</em> is a
/// transport concern the session stamps on at send time (see <see cref="Encode(ushort)"/>),
/// not part of the instruction's identity.
///
/// Wire layout, all multi-byte fields big-endian:
/// <code>
///   [length][sequence][panel][command][data...][crc]
/// </code>
/// <list type="bullet">
/// <item><description><c>length</c> (ushort) counts the bytes that follow it — sequence + panel + command + data + crc.</description></item>
/// <item><description><c>sequence</c> (ushort) is the session's per-command counter; the panel echoes it so the session can match reply to request.</description></item>
/// <item><description><c>panel</c> (byte) is the panel number on the connection (1 for a single IP/network connection).</description></item>
/// <item><description><c>command</c> (ushort) is the command code (see <see cref="DLSProNetCommand"/>).</description></item>
/// <item><description><c>crc</c> (ushort) is the <see cref="DLSProNetCrc"/> 0xD003 CRC over every preceding byte (length + sequence + panel + command + data).</description></item>
/// </list>
/// This re-expresses the network-side framing the DLS client performs in
/// Tyco.TSP.Communications.Instructions.NetworkedDLSPRONETInstructionHelper.AddCommandHeader + AddCRC
/// (the panel-number byte is the networked helper's addition over the base DLSPRONETInstructionHelper;
/// DLS uses the networked helper for IP connections, which is how NeoHub reaches the panel).
/// </summary>
internal readonly record struct DLSProNetInstruction(ushort Command, ReadOnlyMemory<byte> Data)
{
    private const int LengthFieldSize = 2;
    private const int SequenceFieldSize = 2;
    private const int PanelFieldSize = 1;
    private const int CommandFieldSize = 2;
    private const int CrcSize = 2;

    // Bytes before the data: length + sequence + panel + command.
    private const int HeaderSize = LengthFieldSize + SequenceFieldSize + PanelFieldSize + CommandFieldSize;

    // Non-data bytes in a frame: header + trailing CRC.
    private const int OverheadSize = HeaderSize + CrcSize;

    public DLSProNetInstruction(DLSProNetCommand command, ReadOnlyMemory<byte> data)
        : this((ushort)command, data) { }

    public DLSProNetCommand CommandCode => (DLSProNetCommand)Command;

    /// <summary>
    /// Serialize this instruction to its wire bytes under the given per-command
    /// <paramref name="sequence"/> number and <paramref name="panelNumber"/> (both assigned and
    /// owned by the session).
    /// </summary>
    public byte[] Encode(ushort sequence, byte panelNumber)
    {
        var data = Data.Span;
        int total = OverheadSize + data.Length;
        var buffer = new byte[total];

        ushort bytesToFollow = (ushort)(total - LengthFieldSize);
        buffer[0] = bytesToFollow.HighByte();
        buffer[1] = bytesToFollow.LowByte();
        buffer[2] = sequence.HighByte();
        buffer[3] = sequence.LowByte();
        buffer[4] = panelNumber;
        buffer[5] = Command.HighByte();
        buffer[6] = Command.LowByte();
        data.CopyTo(buffer.AsSpan(HeaderSize));

        ushort crc = DLSProNetCrc.Calculate(buffer.AsSpan(0, total - CrcSize));
        buffer[total - CrcSize] = crc.HighByte();
        buffer[total - 1] = crc.LowByte();
        return buffer;
    }

    /// <summary>
    /// Parse and validate a response envelope: verifies the declared length and the trailing
    /// CRC, then returns the echoed sequence and panel numbers alongside the command and its
    /// data. The session checks the sequence against the request it sent.
    /// </summary>
    public static Result<(ushort Sequence, byte PanelNumber, DLSProNetInstruction Instruction)> Decode(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < OverheadSize)
            return Fail($"Instruction too short: {buffer.Length} bytes");

        ushort declaredLength = MakeWord(buffer[0], buffer[1]);
        if (declaredLength != buffer.Length - LengthFieldSize)
            return Fail($"Length mismatch: header declares {declaredLength}, actual {buffer.Length - LengthFieldSize}");

        ushort expected = DLSProNetCrc.Calculate(buffer[..^CrcSize]);
        ushort actual = MakeWord(buffer[^CrcSize], buffer[^1]);
        if (expected != actual)
            return Fail($"CRC mismatch: expected 0x{expected:X4}, got 0x{actual:X4}");

        ushort sequence = MakeWord(buffer[2], buffer[3]);
        byte panelNumber = buffer[4];
        ushort command = MakeWord(buffer[5], buffer[6]);
        var data = buffer[HeaderSize..^CrcSize].ToArray();
        return Result<(ushort, byte, DLSProNetInstruction)>.Ok((sequence, panelNumber, new DLSProNetInstruction(command, data)));
    }

    private static Result<(ushort Sequence, byte PanelNumber, DLSProNetInstruction Instruction)> Fail(string message) =>
        Result<(ushort, byte, DLSProNetInstruction)>.Fail(TLinkErrorCode.PacketParseError, message);

    // Non-data bytes in a short-legacy frame: a 1-byte length + a 1-byte command + the trailing CRC.
    private const int ShortLegacyOverheadSize = 1 + 1 + CrcSize;

    /// <summary>
    /// Serialize this instruction in the <em>short-legacy</em> DLSProNet framing used by communicators
    /// that speak the Short-Legacy dialect (and reject the networked framing with a CRC NACK):
    /// <code>
    ///   [length:1][command:1][data...][crc:2]
    /// </code>
    /// <paramref name="length"/> is <c>total - 1</c> (one byte); <paramref name="command"/> is the low byte
    /// of <see cref="Command"/>; the CRC is the same <see cref="DLSProNetCrc"/> 0xD003 value, big-endian,
    /// over every byte before it. There is no sequence or panel byte. This mirrors the DLS client's
    /// Tyco.TSP.Communications.LegacyInstructions.ShortLegacyInstructionHelper (AddCommandHeader, where
    /// <c>buffer[0] = length</c>, <c>buffer[1] = command low byte</c>, data at offset 2, then AddCRC).
    /// </summary>
    public byte[] EncodeShortLegacy()
    {
        var data = Data.Span;
        int total = ShortLegacyOverheadSize + data.Length;
        var buffer = new byte[total];

        buffer[0] = (byte)(total - 1);
        buffer[1] = Command.LowByte();
        data.CopyTo(buffer.AsSpan(2));

        ushort crc = DLSProNetCrc.Calculate(buffer.AsSpan(0, total - CrcSize));
        buffer[total - CrcSize] = crc.HighByte();
        buffer[total - 1] = crc.LowByte();
        return buffer;
    }

    /// <summary>
    /// Parse and validate a short-legacy response envelope (see <see cref="EncodeShortLegacy"/>):
    /// verifies the 1-byte length and the trailing CRC, then returns the 1-byte command and its data.
    /// Short-legacy responses carry no sequence number, so the session cannot match reply to request
    /// by sequence (the panel answers in order). The NACK command in this dialect is 0x51 (the low byte
    /// of the networked <see cref="DLSProNetCommand.ErrorData"/>); see <see cref="DLSProNetNack"/>.
    /// </summary>
    public static Result<DLSProNetInstruction> DecodeShortLegacy(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < ShortLegacyOverheadSize)
            return Result<DLSProNetInstruction>.Fail(
                TLinkErrorCode.PacketParseError, $"Short-legacy instruction too short: {buffer.Length} bytes");

        int declaredLength = buffer[0];
        if (declaredLength != buffer.Length - 1)
            return Result<DLSProNetInstruction>.Fail(
                TLinkErrorCode.PacketParseError,
                $"Short-legacy length mismatch: header declares {declaredLength}, actual {buffer.Length - 1}");

        ushort expected = DLSProNetCrc.Calculate(buffer[..^CrcSize]);
        ushort actual = MakeWord(buffer[^CrcSize], buffer[^1]);
        if (expected != actual)
            return Result<DLSProNetInstruction>.Fail(
                TLinkErrorCode.PacketParseError, $"Short-legacy CRC mismatch: expected 0x{expected:X4}, got 0x{actual:X4}");

        ushort command = buffer[1];
        var data = buffer[2..^CrcSize].ToArray();
        return Result<DLSProNetInstruction>.Ok(new DLSProNetInstruction(command, data));
    }

    private static ushort MakeWord(byte hi, byte lo) => (ushort)(hi << 8 | lo);
}
