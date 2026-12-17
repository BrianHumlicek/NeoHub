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
/// The DLSProNet instruction envelope (L3), carried as the TLink frame payload.
/// Layout, all multi-byte fields big-endian:
/// <code>
///   [length][command][data...][checksum]
/// </code>
/// <list type="bullet">
/// <item><description><c>length</c> (ushort) counts the bytes that follow it — command + data + checksum.</description></item>
/// <item><description><c>command</c> (ushort) is the command code (see <see cref="DLSProNetCommand"/>).</description></item>
/// <item><description><c>checksum</c> (ushort) is the unsigned sum of every preceding byte (length + command + data).</description></item>
/// </list>
/// This re-expresses the panel-side framing the DLS client performs in
/// TLInstructionHelper.AddCommandHeader + Instructions.AddChecksum.
/// </summary>
internal readonly record struct DLSProNetInstruction(ushort Command, ReadOnlyMemory<byte> Data)
{
    private const int LengthFieldSize = 2;
    private const int CommandFieldSize = 2;
    private const int ChecksumSize = 2;
    private const int OverheadSize = LengthFieldSize + CommandFieldSize + ChecksumSize;

    public DLSProNetInstruction(DLSProNetCommand command, ReadOnlyMemory<byte> data)
        : this((ushort)command, data) { }

    public DLSProNetCommand CommandCode => (DLSProNetCommand)Command;

    /// <summary>Serialize this instruction to its wire bytes.</summary>
    public byte[] Encode()
    {
        var data = Data.Span;
        int total = OverheadSize + data.Length;
        var buffer = new byte[total];

        ushort bytesToFollow = (ushort)(total - LengthFieldSize);
        buffer[0] = bytesToFollow.HighByte();
        buffer[1] = bytesToFollow.LowByte();
        buffer[2] = Command.HighByte();
        buffer[3] = Command.LowByte();
        data.CopyTo(buffer.AsSpan(LengthFieldSize + CommandFieldSize));

        ushort checksum = Sum(buffer.AsSpan(0, total - ChecksumSize));
        buffer[total - ChecksumSize] = checksum.HighByte();
        buffer[total - 1] = checksum.LowByte();
        return buffer;
    }

    /// <summary>
    /// Parse and validate an instruction envelope: verifies the declared length
    /// and the trailing checksum before returning the command and its data.
    /// </summary>
    public static Result<DLSProNetInstruction> Decode(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < OverheadSize)
            return Result<DLSProNetInstruction>.Fail(
                TLinkErrorCode.PacketParseError, $"Instruction too short: {buffer.Length} bytes");

        ushort declaredLength = MakeWord(buffer[0], buffer[1]);
        if (declaredLength != buffer.Length - LengthFieldSize)
            return Result<DLSProNetInstruction>.Fail(
                TLinkErrorCode.PacketParseError,
                $"Length mismatch: header declares {declaredLength}, actual {buffer.Length - LengthFieldSize}");

        ushort expected = Sum(buffer[..^ChecksumSize]);
        ushort actual = MakeWord(buffer[^ChecksumSize], buffer[^1]);
        if (expected != actual)
            return Result<DLSProNetInstruction>.Fail(
                TLinkErrorCode.PacketParseError,
                $"Checksum mismatch: expected 0x{expected:X4}, got 0x{actual:X4}");

        ushort command = MakeWord(buffer[2], buffer[3]);
        var data = buffer[(LengthFieldSize + CommandFieldSize)..^ChecksumSize].ToArray();
        return new DLSProNetInstruction(command, data);
    }

    private static ushort Sum(ReadOnlySpan<byte> bytes)
    {
        ushort sum = 0;
        foreach (var b in bytes)
            sum += b;
        return sum;
    }

    private static ushort MakeWord(byte hi, byte lo) => (ushort)(hi << 8 | lo);
}
